using PeachDrawing.Text.Shaping;
using PeachDrawing.Text.Unicode;
using System;
using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Globalization;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Text;
using PeachDrawing.Text.Internal.Fonts.OpenType;
using PeachDrawing.Text.Internal.Text.Shaping;
using PeachDrawing.Text.Internal.Text.Shaping.Arabic;
using PeachDrawing.Text.Internal.Text.Shaping.Indic;
using PeachDrawing.Text.Internal.Text.Shaping.Khmer;
using PeachDrawing.Text.Internal.Text.Shaping.Use;

namespace PeachDrawing.Text.Internal.Text
{
    /// <summary>
    /// Turns text into a shaped glyph run: a 1:1 codepoint-to-glyph <c>cmap</c> mapping (via
    /// <see cref="OpenTypeDescriptor.CharCodeToGlyphIndex"/>), followed by GSUB substitution -
    /// ligature (Lookup Type 4), single (Type 1), multiple (Type 2), alternate (Type 3), and
    /// contextual/chaining (Types 5/6, formats 1/2/3) substitution - when the font has a <c>GSUB</c>
    /// table and the requested <see cref="ShapeSettings"/> call for it. `lookupFlag`-driven
    /// mark filtering (ligature component matching only - see <see cref="GlyphSequenceFilter"/>) and
    /// per-language (non-default `LangSys`) feature selection are both honored via
    /// <see cref="GdefTable"/>/<see cref="OpenTypeLanguageTags"/>.
    /// This is general text-processing logic built from <c>PeachDrawing.Text.Internal.Fonts.OpenType</c>'s table data,
    /// hence its own <c>PeachDrawing.Text.Internal.Text</c> namespace - see <see cref="HyphenationEngine"/> for the same
    /// reasoning applied to hyphenation.
    ///
    /// This is the single glyph-walk every text-drawing/measuring call site shares
    /// (<c>FontHelper.MeasureString</c>, <c>PdfGraphicsRenderer.DrawString</c>,
    /// <c>ColorGlyphPainter.Paint</c>, <c>PdfCanvas.GetTextOutline</c>, <c>CharacterMapInfo</c>) -
    /// previously each re-derived "codepoint to glyph" independently.
    /// </summary>
    internal static class GsubShaper
    {
        // Guards ApplyMatchedLookups against a pathological/adversarial font nesting indefinitely -
        // real fonts never chain nested contextual lookups anywhere near this deep.
        private const int MaxNestedContextDepth = 8;

        // The fallback script preference used when a run carries no ShapeSettings.ScriptTag (or
        // that tag isn't in the font's own ScriptList) - "latn" covers the common case, "DFLT" the
        // fallback GsubTable itself falls back to the font's first script if neither is present.
        // Internal (not private) so OpenTypeDescriptor.SupportsFeatureTags can check general capability
        // against this same default chain.
        internal static readonly IReadOnlyList<string> ScriptPreference = ["latn", "DFLT"];

        /// <summary>
        /// Builds the ordered script-tag preference <c>GsubTable.GetActiveLookupIndices</c> tries: the
        /// run's own resolved OpenType script tag first (when the caller supplied one - see
        /// <see cref="ShapeSettings.ScriptTag"/>, typically <see cref="OpenTypeScriptTags.Resolve"/>
        /// applied to a run's <see cref="ScriptRunResolver"/>-resolved script), falling back to
        /// <see cref="ScriptPreference"/>'s existing <c>"latn"</c>/<c>"DFLT"</c> chain - never worse than
        /// before this parameter existed for a run that doesn't supply one, or whose script isn't in the
        /// font's own <c>ScriptList</c> (<c>GetActiveLookupIndices</c> already tries each preference in
        /// order and falls through).
        /// </summary>
        internal static IReadOnlyList<string> ResolveScriptPreference(string? scriptTag) => scriptTag switch
        {
            null => ScriptPreference,
            // An Indic script has newer tags that a font can carry beside the old one; the newest it has is the one used.
            "deva" => ["dev3", "dev2", "deva", "DFLT", "dflt", "latn"],
            "beng" => ["bng3", "bng2", "beng", "DFLT", "dflt", "latn"],
            "guru" => ["gur3", "gur2", "guru", "DFLT", "dflt", "latn"],
            "gujr" => ["gjr3", "gjr2", "gujr", "DFLT", "dflt", "latn"],
            "orya" => ["ory3", "ory2", "orya", "DFLT", "dflt", "latn"],
            "taml" => ["tml3", "tml2", "taml", "DFLT", "dflt", "latn"],
            "telu" => ["tel3", "tel2", "telu", "DFLT", "dflt", "latn"],
            "knda" => ["knd3", "knd2", "knda", "DFLT", "dflt", "latn"],
            "mlym" => ["mlm3", "mlm2", "mlym", "DFLT", "dflt", "latn"],
            _ => [scriptTag, .. ScriptPreference],
        };

        /// <summary>Whether text with this script tag is Indic, so that the font decides which shaper it gets.</summary>
        internal static bool IsIndic(string? scriptTag) =>
            scriptTag is "deva" or "beng" or "guru" or "gujr" or "orya" or "taml" or "telu" or "knda" or "mlym";

        // GsubTable instances are cached and shared process-wide (owned by the cached
        // OpenTypeFontface), so the lookup-index sets computed from them are cached the same way -
        // otherwise every shaped word would re-walk ScriptList/FeatureList from scratch. The value
        // maps each active lookup index to the alternate-glyph index an Alternate Substitution (Type
        // 3) lookup at that index should use - 0 (the first/default alternate) for every boolean
        // feature request (caps/numeric/east-asian/ligatures, and a bare font-feature-settings tag),
        // or <value> - 1 for an explicit font-feature-settings tag with an integer greater than 1, per
        // CSS Fonts Level 3's "the value selects the Nth glyph alternate" rule. A lookup of any other
        // type at that index ignores the paired value entirely.
        private static readonly ConditionalWeakTable<GsubTable, ConcurrentDictionary<ShapeSettings, KeyValuePair<int, int>[]>> LookupIndexCache = [];

        // Every tag any font-variant-* longhand (ligatures/caps/numeric/east-asian) can itself
        // produce - an explicit font-feature-settings entry for one of these is always superseded by
        // the dedicated longhand's own request (CSS Fonts precedence: font-variant-* always wins over
        // font-feature-settings for a tag it already controls), never treated as an independent
        // request of its own. See GetActiveLookupIndices below.
        private static readonly IReadOnlySet<string> ReservedTags = new HashSet<string>
        {
            "liga", "clig", "rlig", "dlig", "hlig", "calt",
            "smcp", "c2sc", "pcap", "c2pc", "unic", "titl",
            "lnum", "onum", "pnum", "tnum", "frac", "afrc", "ordn", "zero",
            "jp78", "jp83", "jp90", "jp04", "smpl", "trad", "fwid", "pwid", "ruby",
            "subs", "sups",
        };

        private static readonly IReadOnlySet<string> EmptyTags = new HashSet<string>();
        private static readonly IReadOnlySet<string> SmallCapsTags = new HashSet<string> { "smcp" }.ToFrozenSet();
        private static readonly IReadOnlySet<string> AllSmallCapsTags = new HashSet<string> { "smcp", "c2sc" }.ToFrozenSet();
        private static readonly IReadOnlySet<string> PetiteCapsTags = new HashSet<string> { "pcap" }.ToFrozenSet();
        private static readonly IReadOnlySet<string> AllPetiteCapsTags = new HashSet<string> { "pcap", "c2pc" }.ToFrozenSet();
        private static readonly IReadOnlySet<string> UnicaseTags = new HashSet<string> { "unic" }.ToFrozenSet();
        private static readonly IReadOnlySet<string> TitlingCapsTags = new HashSet<string> { "titl" }.ToFrozenSet();
        private static readonly IReadOnlySet<string> SubscriptTags = new HashSet<string> { "subs" }.ToFrozenSet();
        private static readonly IReadOnlySet<string> SuperscriptTags = new HashSet<string> { "sups" }.ToFrozenSet();

        /// <summary>
        /// The GSUB feature tag(s) that implement <paramref name="capsFeature"/> - the single source
        /// of truth for the CSS <c>font-variant-caps</c> keyword -&gt; OpenType tag mapping, used both
        /// by <see cref="Shape(OpenTypeDescriptor, string, ShapeSettings)"/>'s own tag computation and by <see cref="OpenTypeDescriptor.SupportsFeatureTags"/>
        /// callers building a capability-query tag set for a given keyword.
        /// </summary>
        public static IReadOnlySet<string> GetFeatureTags(CapsMode capsFeature) => capsFeature switch
        {
            CapsMode.SmallCaps => SmallCapsTags,
            CapsMode.AllSmallCaps => AllSmallCapsTags,
            CapsMode.PetiteCaps => PetiteCapsTags,
            CapsMode.AllPetiteCaps => AllPetiteCapsTags,
            CapsMode.Unicase => UnicaseTags,
            CapsMode.TitlingCaps => TitlingCapsTags,
            _ => EmptyTags,
        };

        /// <summary>
        /// The GSUB feature tag(s) that implement <paramref name="positionFeature"/> - the single source
        /// of truth for the CSS <c>font-variant-position</c> keyword -&gt; OpenType tag mapping, used both
        /// by <see cref="Shape(OpenTypeDescriptor, string, ShapeSettings)"/>'s own tag computation and by the capability query that decides whether
        /// a run gets real substitution or a synthesized sub/superscript.
        /// </summary>
        public static IReadOnlySet<string> GetFeatureTags(SubSuperMode positionFeature) => positionFeature switch
        {
            SubSuperMode.Sub => SubscriptTags,
            SubSuperMode.Super => SuperscriptTags,
            _ => EmptyTags,
        };

        /// <summary>Returns a mutable list so <see cref="GposPositioner.Apply"/> can add its own
        /// positioning deltas in place after GSUB substitution runs - see
        /// <see cref="OpenTypeDescriptor.Shape"/>, the only real caller (returned to its own callers
        /// as <c>IReadOnlyList&lt;PlacedGlyph&gt;</c>).</summary>
        public static List<PlacedGlyph> Shape(OpenTypeDescriptor descriptor, string text, ShapeSettings features) =>
            Shape(descriptor, text, features, out _);

        /// <summary>As <see cref="Shape(OpenTypeDescriptor, string, ShapeSettings)"/>, also telling whether the Universal Shaping
        /// Engine shaped the run, which changes how its marks are spaced.</summary>
        public static List<PlacedGlyph> Shape(OpenTypeDescriptor descriptor, string text, ShapeSettings features, out bool universal)
        {
            universal = false;
            // Sinhala is the Universal Shaping Engine's, which a font made for no script in particular does not get.
            if (features.ScriptTag == "sinh" && descriptor.SubstitutionTable?.FindScriptTag(ResolveScriptPreference("sinh")) is "DFLT" or "dflt" or "latn")
                features = features with { UseCategories = null };

            // HarfBuzz's Universal, Indic and Khmer shapers do not let their substitutions skip a joiner.
            bool joinersBlock = features.UseCategories is { Count: > 0 } || features.KhmerCategories is { Count: > 0 };
            List<PlacedGlyph> glyphs = MapToGlyphs(descriptor, text, features.EmojiMode, joinersBlock);
            bool indic = IsIndic(features.ScriptTag);
            if (glyphs.Count == 0 || IsEmpty(features) && !indic)
                return glyphs;

            // GSUB substitution isn't a realistic case for symbol-encoded fonts (Wingdings et al.),
            // and their remapped codepoints would need separate coverage-matching logic - skip rather
            // than risk mismatched substitutions.
            if (descriptor.FontFace.cmap.symbol)
                return glyphs;

            GsubTable? gsub = descriptor.SubstitutionTable;
            if (gsub is null)
                return glyphs;

            GdefTable? gdef = descriptor.FontFace.gdef?.Table;

            // Which shaper an Indic script gets depends on the script tag the font was made for, as it does in HarfBuzz: a font
            // made for no script in particular gets none, a version 3 tag the Universal Shaping Engine, anything else the Indic one.
            if (indic)
            {
                var preference = ResolveScriptPreference(features.ScriptTag);
                string? chosen = gsub.FindScriptTag(preference);
                if (chosen is "DFLT" or "dflt" or "latn")
                {
                    features = features with { UseCategories = null };
                }
                else if (chosen?.EndsWith('3') == true)
                {
                    features = features with { UseCategories = features.UseCategories ?? ClassifyForUse(text) };
                    if (!joinersBlock)
                        glyphs = MapToGlyphs(descriptor, text, features.EmojiMode, joinersBlock: true);
                }
                else
                {
                    var languageTag = features.LanguageSystemTag ?? OpenTypeLanguageTags.ResolveSystemTag(features.Language);
                    KeyValuePair<int, int>[] userLookups = GetActiveLookupIndices(gsub, features with { UseCategories = null, IsIndicShaped = true });
                    IndicShaper.Shape(descriptor, gsub, gdef, text, glyphs, features.ScriptTag!, chosen, preference, languageTag, userLookups);
                    for (var i = 0; i < glyphs.Count; i++)
                    {
                        ShapingGlyphState state = glyphs[i].State!;
                        bool joiner = (state.IsZwj || state.IsZwnj) && !state.Substituted;
                        glyphs[i] = glyphs[i] with
                        {
                            State = null,
                            KeepsMarkAdvance = true,
                            // Positioning looks past a joiner, as HarfBuzz does.
                            IsScriptJoiner = joiner,
                        };
                    }
                    return glyphs;
                }
            }

            if (features.JoiningForms is { Count: > 0 } joiningForms)
            {
                var languageTag = features.LanguageSystemTag ?? OpenTypeLanguageTags.ResolveSystemTag(features.Language);
                var scriptPreference = ResolveScriptPreference(features.ScriptTag);

                // Captured by ClusterStart BEFORE the ccmp/locl pre-stage runs just below - that stage
                // can change glyphs' count (e.g. decomposing one codepoint into a base + mark glyph, see
                // its own remarks), so "joiningForms[i] describes glyphs[i]" stops being true the moment
                // it does. ClusterStart (the source codepoint's own UTF-16 offset) survives a Type 2
                // expansion untouched on the resulting first/primary glyph (ApplyMultipleSubstitutionAt's
                // own convention), so keying on it instead of raw position is what keeps every later
                // lookup pointed at the right glyph regardless of how many glyphs an earlier stage
                // inserted or removed.
                Dictionary<int, ArabicJoiningForm>? formsByClusterStart = null;
                for (var i = 0; i < glyphs.Count && i < joiningForms.Count; i++)
                {
                    if (joiningForms[i] == ArabicJoiningForm.None)
                        continue;
                    (formsByClusterStart ??= [])[glyphs[i].ClusterStart] = joiningForms[i];
                }

                if (formsByClusterStart is not null)
                {
                    // ccmp/locl run in their own stage BEFORE positional joining-form substitution,
                    // matching HarfBuzz's own collect_features_arabic staging (both are enabled ahead of
                    // its own isol/init/medi/fina loop). This is not a stylistic nicety: some real fonts
                    // (confirmed directly against Noto Sans Arabic) define ccmp rules that decompose a
                    // precomposed dotted letter into a base glyph + separate combining-mark glyph, and
                    // the base glyph - not the original precomposed one - is what the font's own
                    // init/medi/fina coverage tables are actually keyed on. Skipping this stage means
                    // positional substitution silently no-ops for exactly the letters that need
                    // decomposing first, on a real font that happens to use this technique - found by
                    // rasterizing real output during development, not by reading the spec alone (see
                    // this fix's own recent-fixes entry).
                    foreach (int lookupIndex in gsub.GetActiveLookupIndices(scriptPreference, languageTag, CcmpLoclTags))
                        ApplyLookup(gsub, lookupIndex, alternateIndex: 0, glyphs, gdef);

                    // Positional joining-form substitution (isol/fina/fin2/fin3/medi/med2/init) runs in
                    // its own dedicated stage BEFORE the general feature pass below, matching HarfBuzz's
                    // own staged application order (see ArabicJoiningShaper's own remarks): rlig/calt/liga
                    // must see the already-joining-form-selected glyphs (e.g. a lam-alef ligature rule is
                    // keyed on the specific joining-form glyphs, not the nominal isolated ones), never the
                    // reverse. This runs independent of whether any other feature is requested, so it
                    // can't be skipped by the "no active lookups at all" early-return just below.
                    ApplyArabicJoiningFeatures(gsub, glyphs, formsByClusterStart, languageTag, scriptPreference);
                }
            }

            if (features.UseCategories is { Count: > 0 } useCategories)
            {
                var languageTag = features.LanguageSystemTag ?? OpenTypeLanguageTags.ResolveSystemTag(features.Language);
                var scriptPreference = ResolveScriptPreference(features.ScriptTag);
                ApplyUseShaping(descriptor, gsub, text, glyphs, useCategories, languageTag, scriptPreference, gdef);
                universal = true;
            }

            if (features.KhmerCategories is { Count: > 0 } khmerCategories)
            {
                var languageTag = features.LanguageSystemTag ?? OpenTypeLanguageTags.ResolveSystemTag(features.Language);
                var scriptPreference = ResolveScriptPreference(features.ScriptTag);
                ApplyKhmerShaping(gsub, glyphs, khmerCategories, languageTag, scriptPreference, gdef);
            }

            KeyValuePair<int, int>[] lookupIndices = GetActiveLookupIndices(gsub, features);

            // Under the Universal Shaping Engine every lookup sees past a ZWNJ around a substitution, and its presentation
            // features leave a ZWJ to the font.
            LookupScope generalScope = universal
                ? new LookupScope(ShapingGlyphState.GlobalMask, PerSyllable: false, AutoZwnj: true, AutoZwj: true)
                : default;
            HashSet<int>? presentation = universal
                ? [.. gsub.GetActiveLookupIndices(ResolveScriptPreference(features.ScriptTag),
                    features.LanguageSystemTag ?? OpenTypeLanguageTags.ResolveSystemTag(features.Language), UsePresentationTags)]
                : null;

            // One pass over the combined, font-LookupList-index-ordered set, dispatching each lookup
            // by its real type - this is what makes cross-feature lookup ordering (e.g. a caps
            // substitution feeding into a later ligature match, or vice versa) match real OpenType
            // application order, rather than an arbitrary code-imposed order from separate passes.
            foreach ((int lookupIndex, int alternateIndex) in lookupIndices)
            {
                try
                {
                    ApplyLookup(gsub, lookupIndex, alternateIndex, glyphs, gdef,
                        presentation?.Contains(lookupIndex) == true ? generalScope with { AutoZwj = false } : generalScope);
                }
                catch (Exception ex) when (ex is IndexOutOfRangeException or ArgumentOutOfRangeException or OverflowException or InvalidOperationException)
                {
                    // A lookup the font's own data cannot be read for (a damaged table) is skipped, not fatal to the text.
                }
            }

            if (universal)
            {
                for (var i = 0; i < glyphs.Count; i++)
                    glyphs[i] = glyphs[i] with { State = null };
            }

            return glyphs;
        }

        private static UseCategory[] ClassifyForUse(string text)
        {
            var categories = new List<UseCategory>(text.Length);
            foreach (Rune rune in text.EnumerateRunes())
                categories.Add(UseCategoryClassifier.Classify(rune.Value));
            return [.. categories];
        }

        /// <summary>The <c>ccmp</c>/<c>locl</c> feature tags - see <see cref="Shape(OpenTypeDescriptor, string, ShapeSettings)"/>'s own remarks on
        /// why these need their own pre-stage ahead of positional joining-form substitution.</summary>
        private static readonly IReadOnlySet<string> CcmpLoclTags = new HashSet<string> { "ccmp", "locl" };

        /// <summary>Applies one lookup under a shaper's restrictions on which glyphs it may act on and match across.</summary>
        internal static void ApplyScopedLookup(GsubTable gsub, int lookupIndex, int alternateIndex, List<PlacedGlyph> glyphs, GdefTable? gdef,
            LookupScope scope)
        {
            try
            {
                ApplyLookup(gsub, lookupIndex, alternateIndex, glyphs, gdef, scope);
            }
            catch (Exception ex) when (ex is IndexOutOfRangeException or ArgumentOutOfRangeException or OverflowException or InvalidOperationException)
            {
                // A lookup the font's own data cannot be read for (a damaged table) is skipped, not fatal to the text.
            }
        }

        /// <summary>
        /// Dispatches one lookup by its real (post-Extension-unwrapping) type - the single switch every
        /// stage of <see cref="Shape(OpenTypeDescriptor, string, ShapeSettings)"/> shares (the main per-feature pass, and the <c>ccmp</c>/<c>locl</c>
        /// pre-stage <see cref="ShapeSettings.JoiningForms"/> needs), so a lookup type gains
        /// support in exactly one place regardless of which stage ends up needing it.
        /// </summary>
        private static void ApplyLookup(GsubTable gsub, int lookupIndex, int alternateIndex, List<PlacedGlyph> glyphs, GdefTable? gdef,
            LookupScope scope = default)
        {
            switch (gsub.GetResolvedLookupType(lookupIndex))
            {
                case 1:
                    if (gsub.GetSingleSubstitutionLookup(lookupIndex) is { } singleSub)
                        ApplySingleSubstitutionLookup(singleSub, glyphs, scope);
                    break;
                case 2:
                    if (gsub.GetMultipleSubstitutionLookup(lookupIndex) is { } multiSub)
                        ApplyMultipleSubstitutionLookup(multiSub, glyphs, scope);
                    break;
                case 3:
                    if (gsub.GetAlternateSubstitutionLookup(lookupIndex) is { } altSub)
                        ApplyAlternateSubstitutionLookup(altSub, glyphs, alternateIndex, scope);
                    break;
                case 4:
                    if (gsub.GetLigatureLookup(lookupIndex) is { } lig)
                        ApplyLigatureLookup(lig, glyphs, gdef, scope);
                    break;
                case 5:
                    if (gsub.GetContextualLookup(lookupIndex) is { } contextual)
                    {
                        CoverageTable? contextualMfs = contextual.MarkFilteringSetIndex is { } cMfs ? gdef?.GetMarkGlyphSet(cMfs) : null;
                        ApplySequenceContextLookup(gsub, contextual.Subtables, glyphs, gdef, contextual.LookupFlag, contextualMfs, scope);
                    }
                    break;
                case 6:
                    if (gsub.GetChainingContextLookup(lookupIndex) is { } chaining)
                    {
                        CoverageTable? chainingMfs = chaining.MarkFilteringSetIndex is { } chMfs ? gdef?.GetMarkGlyphSet(chMfs) : null;
                        ApplySequenceContextLookup(gsub, chaining.Subtables, glyphs, gdef, chaining.LookupFlag, chainingMfs, scope);
                    }
                    break;
                case 8:
                    if (gsub.GetReverseChainSingleSubstLookup(lookupIndex) is { } reverseChain)
                    {
                        CoverageTable? reverseChainMfs = reverseChain.MarkFilteringSetIndex is { } rcMfs ? gdef?.GetMarkGlyphSet(rcMfs) : null;
                        ApplyReverseChainSingleSubstitutionLookup(reverseChain, glyphs, gdef, reverseChainMfs, scope);
                    }
                    break;
                // Any other/unresolved type: silently skipped, matching the pre-existing behavior for
                // unsupported lookup types (see file-header gap note).
            }
        }

        // internal rather than private: lets a test prove JoiningForms alone (with every other field at
        // its "empty" value) does NOT trip this early-return - see ApplyArabicJoiningFeatures's own
        // synthetic tests.
        internal static bool IsEmpty(ShapeSettings features) =>
            features.Ligatures == LigatureSet.None
            && features.Caps == CapsMode.None
            && features.Numeric == NumeralSet.None
            && features.EastAsian == EastAsianSet.None
            && features.Position == SubSuperMode.None
            && (features.ExplicitFeatures is null || features.ExplicitFeatures.Count == 0)
            && (features.JoiningForms is null || features.JoiningForms.Count == 0)
            && (features.UseCategories is null || features.UseCategories.Count == 0)
            && (features.KhmerCategories is null || features.KhmerCategories.Count == 0);

        private static List<PlacedGlyph> MapToGlyphs(OpenTypeDescriptor descriptor, string text, EmojiMode emojiMode, bool joinersBlock)
        {
            var result = new List<PlacedGlyph>(text.Length);
            bool symbol = descriptor.FontFace.cmap.symbol;
            int clusterStart = 0;
            int previousCodepoint = -1;

            foreach (Rune rune in text.EnumerateRunes())
            {
                int utf16Length = rune.Utf16SequenceLength;
                Rune lookup = rune;
                if (symbol && rune.Value <= 0xFFFF)
                    lookup = new Rune(rune.Value | (descriptor.FontFace.os2.usFirstCharIndex & 0xFF00));

                int glyphIndex = descriptor.CharCodeToGlyphIndex(lookup);

                // A control character is drawn as the font's missing-glyph shape whatever the font maps it to (css-text-3 §4.1: a control
                // other than tab and the segment breaks must be visible); many fonts map the C0 controls to blank glyphs, which would
                // hide it. A tab and the line breaks are not drawn as glyphs and are handled before the text reaches here.
                if (rune.Value is < 0x20 and not (0x09 or 0x0A or 0x0D) or 0x7F or (>= 0x80 and <= 0x9F))
                    glyphIndex = 0;

                // A character asked to be drawn in a presentation - by the selector after it, or by
                // font-variant-emoji standing in for one - takes the font's dedicated glyph for that
                // sequence when its cmap format 14 has one (a non-default UVS record).
                if (glyphIndex != 0)
                {
                    var presentation = EmojiProperties.ResolveAt(emojiMode, text, clusterStart);
                    if (presentation != EmojiPresentation.NoPreference
                        && descriptor.LookupVariationSequence(rune.Value, EmojiProperties.SelectorFor(presentation), out int presentationGlyph) == VariationSequenceSupport.NonDefault)
                    {
                        glyphIndex = presentationGlyph;
                    }
                }

                // A variation selector never contributes an independent glyph advance, even when a font
                // maps it in its ordinary cmap. Other default ignorables are hidden when unmapped; a real
                // mapped glyph remains available to GSUB (notably for ZWJ-driven emoji composition).
                // A bidi control is hidden whatever the font maps it to: it takes no part in substitution and a font's glyph for it is blank, but would take its advance and letter spacing.
                var hiddenIgnorable = UnicodeDefaultIgnorables.IsVariationSelector(rune.Value)
                    || UnicodeDefaultIgnorables.IsBidiControl(rune.Value)
                    || glyphIndex == 0 && UnicodeDefaultIgnorables.IsDefaultIgnorable(rune.Value);

                // Any other variation selector after a base the font gives a dedicated glyph for (a
                // non-default UVS record in cmap format 14) swaps that glyph in for the base's ordinary one
                // (U+FE0E/U+FE0F were handled above, together with font-variant-emoji). The selector itself
                // is still emitted and flagged - it is only deleted at the very end.
                if (UnicodeDefaultIgnorables.IsVariationSelector(rune.Value) && !EmojiProperties.IsPresentationSelector(rune.Value) && result.Count > 0 && previousCodepoint >= 0
                    && descriptor.LookupVariationSequence(previousCodepoint, rune.Value, out int sequenceGlyph) == VariationSequenceSupport.NonDefault)
                {
                    result[^1] = result[^1] with { GlyphIndex = sequenceGlyph };
                }

                result.Add(new PlacedGlyph(glyphIndex, clusterStart, utf16Length, IsHiddenIgnorable: hiddenIgnorable)
                {
                    IsScriptJoiner = joinersBlock && rune.Value is 0x200C or 0x200D,
                    IsContextTransparent = joinersBlock && rune.Value == 0x200D,
                    UnsubstitutedJoinerGlyph = rune.Value is 0x200C or 0x200D ? glyphIndex : null,
                });
                previousCodepoint = rune.Value;
                clusterStart += utf16Length;
            }

            return result;
        }

        private static readonly ArabicJoiningForm[] SomeJoiningForms = [ArabicJoiningForm.None];
        private static readonly UseCategory[] SomeUseCategories = [default];
        private static readonly KhmerCategory[] SomeKhmerCategories = [default];

        /// <summary>
        /// The settings as a key of the lookup caches. Which lookups apply depends only on whether there are per-character
        /// categories, not on what they are, and the lists compare by reference: kept as they are they would add an entry that is
        /// never dropped for every word shaped.
        /// </summary>
        internal static ShapeSettings CacheKey(ShapeSettings features) =>
            features.JoiningForms is null && features.UseCategories is null && features.KhmerCategories is null ? features : features with
            {
                JoiningForms = features.JoiningForms is { Count: > 0 } ? SomeJoiningForms : null,
                UseCategories = features.UseCategories is { Count: > 0 } ? SomeUseCategories : null,
                KhmerCategories = features.KhmerCategories is { Count: > 0 } ? SomeKhmerCategories : null,
            };

        // An array, not the sorted collection it is built in: this is enumerated once per shaped word, and enumerating a
        // SortedDictionary allocates its enumerator and the stack behind it every time. The factory is static for the same
        // reason - a lambda capturing the table is a closure and a delegate per call, hit or miss.
        private static KeyValuePair<int, int>[] GetActiveLookupIndices(GsubTable gsub, ShapeSettings features)
        {
            var perTableCache = LookupIndexCache.GetOrCreateValue(gsub);
            return perTableCache.GetOrAdd(CacheKey(features), static (key, gsub) =>
            {
                // Every tag here wants the default (first) glyph alternate if its lookup turns out to
                // be Type 3 - only an explicit font-feature-settings value greater than 1 asks for a
                // later one (collected into customAltIndexByTag below instead).
                var defaultTags = new HashSet<string>
                {
                    // rvrn (Required Variation Alternates) is what a variable font's FeatureVariations use for glyph swaps at a region of
                    // its design space; it is on for every script and always applied first. A font that is not variable has no such feature.
                    "rvrn"
                };
                if (key.IsIndicShaped)
                    defaultTags.Clear();

                // ccmp (Glyph Composition/Decomposition) and locl (Localized Forms) are default-on for
                // every script in the OpenType spec's own feature registry - not opt-in the way liga/dlig
                // are - and every real shaping engine enables them unconditionally. PeachPDF used to reach
                // them only from the two pre-stages just above (Arabic joining, USE), so ordinary text got
                // no ccmp at all. That is not a theoretical gap: a modern COLR emoji font can put *all* of
                // its emoji-sequence ligatures in ccmp and define no liga/rlig whatsoever (confirmed
                // against Noto Color Emoji, whose entire GSUB FeatureList is a single ccmp record), so
                // U+1F1FA U+1F1F8 rendered as the letters "US" instead of the flag, and a tag-sequence
                // flag rendered as a bare black flag. The one sequence that did work - an emoji ZWJ
                // sequence - worked only by accident: ZWJ is Joining_Type=Join_Causing, so it tripped the
                // Arabic pre-stage, which applied ccmp as a side effect.
                //
                // Gated on those two pre-stages NOT having run, because they already applied ccmp/locl for
                // this same glyph list and a second application is not idempotent in general - a Type 2
                // (Multiple Substitution) decomposition would happily decompose its own output again.
                if (!key.IsIndicShaped && key.JoiningForms is not { Count: > 0 } && key.UseCategories is not { Count: > 0 } && key.KhmerCategories is not { Count: > 0 })
                {
                    defaultTags.Add("ccmp");
                    defaultTags.Add("locl");
                }

                // The Universal Shaping Engine's own "standard typographic presentation" group -
                // applied AFTER reordering (see ApplyUseShaping's own staging), so it belongs in this
                // general, font-LookupList-ordered pass rather than ApplyUseShaping's own dedicated
                // pre-reorder stages.
                //
                // Tibetan gets the same group although it has no reordering stage here: its fonts keep
                // subjoined-consonant stacking in abvs/blws (HarfBuzz shapes it through the Universal
                // Shaping Engine, which applies this group to every Tibetan run), and without them སྐ is a
                // base plus a floating mark. Only this group: the engine's basic features (pref, blwf,
                // abvf, half and the rest) are not requested for Tibetan.
                var useShaped = key.UseCategories is { Count: > 0 };
                if (useShaped || key.ScriptTag == "tibt")
                {
                    defaultTags.Add("abvs"); defaultTags.Add("blws");
                    defaultTags.Add("pres"); defaultTags.Add("psts");
                }

                if (useShaped)
                    defaultTags.Add("haln");

                // Khmer's own "other features" group (khmer_features' _KHMER_PRES.._KHMER_PSTS run,
                // HarfBuzz's own collect_features_khmer) - applied globally after clearing per-syllable
                // state entirely, exactly like the Universal Shaping Engine's own equivalent group above
                // (no haln - not one of Khmer's own khmer_features).
                if (key.KhmerCategories is { Count: > 0 })
                {
                    defaultTags.Add("pres"); defaultTags.Add("abvs");
                    defaultTags.Add("blws"); defaultTags.Add("psts");
                }

                if ((key.Ligatures & LigatureSet.Common) != 0)
                {
                    defaultTags.Add("clig");
                    if (!key.IsIndicShaped)
                        defaultTags.Add("liga");
                }
                if ((key.Ligatures & LigatureSet.Required) != 0) defaultTags.Add("rlig");
                if ((key.Ligatures & LigatureSet.Discretionary) != 0) defaultTags.Add("dlig");
                if ((key.Ligatures & LigatureSet.Historical) != 0) defaultTags.Add("hlig");
                if ((key.Ligatures & LigatureSet.Contextual) != 0) defaultTags.Add("calt");

                foreach (string tag in GetFeatureTags(key.Caps)) defaultTags.Add(tag);
                foreach (string tag in GetFeatureTags(key.Position)) defaultTags.Add(tag);

                if ((key.Numeric & NumeralSet.LiningNums) != 0) defaultTags.Add("lnum");
                if ((key.Numeric & NumeralSet.OldstyleNums) != 0) defaultTags.Add("onum");
                if ((key.Numeric & NumeralSet.ProportionalNums) != 0) defaultTags.Add("pnum");
                if ((key.Numeric & NumeralSet.TabularNums) != 0) defaultTags.Add("tnum");
                if ((key.Numeric & NumeralSet.DiagonalFractions) != 0) defaultTags.Add("frac");
                if ((key.Numeric & NumeralSet.StackedFractions) != 0) defaultTags.Add("afrc");
                if ((key.Numeric & NumeralSet.Ordinal) != 0) defaultTags.Add("ordn");
                if ((key.Numeric & NumeralSet.SlashedZero) != 0) defaultTags.Add("zero");

                if ((key.EastAsian & EastAsianSet.Jis78) != 0) defaultTags.Add("jp78");
                if ((key.EastAsian & EastAsianSet.Jis83) != 0) defaultTags.Add("jp83");
                if ((key.EastAsian & EastAsianSet.Jis90) != 0) defaultTags.Add("jp90");
                if ((key.EastAsian & EastAsianSet.Jis04) != 0) defaultTags.Add("jp04");
                if ((key.EastAsian & EastAsianSet.Simplified) != 0) defaultTags.Add("smpl");
                if ((key.EastAsian & EastAsianSet.Traditional) != 0) defaultTags.Add("trad");
                if ((key.EastAsian & EastAsianSet.FullWidth) != 0) defaultTags.Add("fwid");
                if ((key.EastAsian & EastAsianSet.ProportionalWidth) != 0) defaultTags.Add("pwid");
                if ((key.EastAsian & EastAsianSet.Ruby) != 0) defaultTags.Add("ruby");

                Dictionary<string, int>? customAltIndexByTag = null;
                if (key.ExplicitFeatures is not null)
                {
                    foreach ((string tag, int value) in key.ExplicitFeatures)
                    {
                        if (value == 0 || ReservedTags.Contains(tag))
                            continue;

                        if (value >= 2)
                            (customAltIndexByTag ??= [])[tag] = value - 1;
                        else
                            defaultTags.Add(tag);
                    }
                }

                string? languageTag = key.LanguageSystemTag ?? OpenTypeLanguageTags.ResolveSystemTag(key.Language);
                IReadOnlyList<string> scriptPreference = ResolveScriptPreference(key.ScriptTag);

                var result = new SortedDictionary<int, int>();
                if (defaultTags.Count > 0)
                {
                    foreach (int lookupIndex in gsub.GetActiveLookupIndices(scriptPreference, languageTag, defaultTags))
                        result[lookupIndex] = 0;
                }

                if (customAltIndexByTag is not null)
                {
                    foreach ((string tag, int altIndex) in customAltIndexByTag)
                    {
                        foreach (int lookupIndex in gsub.GetActiveLookupIndices(scriptPreference, languageTag, new HashSet<string> { tag }))
                            result[lookupIndex] = altIndex;
                    }
                }

                var ordered = new KeyValuePair<int, int>[result.Count];
                ((ICollection<KeyValuePair<int, int>>)result).CopyTo(ordered, 0);
                return ordered;
            }, gsub);
        }

        private static readonly IReadOnlyDictionary<ArabicJoiningForm, string> JoiningFormTags = new Dictionary<ArabicJoiningForm, string>
        {
            [ArabicJoiningForm.Isol] = "isol",
            [ArabicJoiningForm.Fina] = "fina",
            [ArabicJoiningForm.Fin2] = "fin2",
            [ArabicJoiningForm.Fin3] = "fin3",
            [ArabicJoiningForm.Medi] = "medi",
            [ArabicJoiningForm.Med2] = "med2",
            [ArabicJoiningForm.Init] = "init",
        };

        /// <summary>
        /// Applies each participating glyph's own resolved <see cref="ArabicJoiningForm"/> (see
        /// <see cref="ArabicJoiningShaper"/>) as a GSUB substitution - <c>isol</c>/<c>fina</c>/<c>fin2</c>/
        /// <c>fin3</c>/<c>medi</c>/<c>med2</c>/<c>init</c> are conventionally Lookup Type 1 (a 1:1 glyph
        /// swap), but a real font can equally implement one as Lookup Type 2 (Multiple Substitution)
        /// with a single-glyph output sequence - confirmed directly against Noto Sans Arabic, whose own
        /// <c>init</c>/<c>medi</c>/<c>fina</c> lookups are Type 2 despite being semantically 1:1 - so
        /// both are handled here. <paramref name="formsByClusterStart"/> is keyed by each source
        /// codepoint's own UTF-16 offset (<see cref="PlacedGlyph.ClusterStart"/>) rather than by glyph
        /// position, since <paramref name="glyphs"/> may already have been expanded by an earlier stage
        /// (the <c>ccmp</c>/<c>locl</c> pre-stage <see cref="Shape(OpenTypeDescriptor, string, ShapeSettings)"/> runs immediately before this) - a
        /// glyph with <see cref="PlacedGlyph.ClusterLength"/> 0 is one of that expansion's own trailing
        /// output glyphs (e.g. a mark split off a decomposed base letter), never itself a joining
        /// position, so it's skipped rather than mis-keyed against the wrong source codepoint entirely.
        /// A font whose positional forms are (unusually) implemented as a contextual/chaining lookup
        /// instead of a plain Type 1/2 swap silently gets no substitution here - a documented,
        /// narrower-than-ideal v1 scope (see <c>.claude/accepted-gaps</c>), not a crash.
        /// </summary>
        // internal rather than private: lets tests exercise this directly against a synthetic GsubTable
        // + hand-built glyph list, bypassing cmap/real-text shaping - same rationale as
        // ApplySequenceContextLookup's own internal visibility.
        internal static void ApplyArabicJoiningFeatures(GsubTable gsub, List<PlacedGlyph> glyphs, IReadOnlyDictionary<int, ArabicJoiningForm> formsByClusterStart, string? languageTag, IReadOnlyList<string> scriptPreference)
        {
            // Resolve each requested tag's active lookups once, not once per position.
            Dictionary<string, IReadOnlyList<int>>? lookupsByTag = null;

            for (var pos = 0; pos < glyphs.Count; pos++)
            {
                var glyph = glyphs[pos];
                if (glyph.ClusterLength == 0)
                    continue;
                if (!formsByClusterStart.TryGetValue(glyph.ClusterStart, out var form) || form == ArabicJoiningForm.None)
                    continue;
                if (!JoiningFormTags.TryGetValue(form, out var tag))
                    continue;

                lookupsByTag ??= [];
                if (!lookupsByTag.TryGetValue(tag, out var lookupIndices))
                {
                    var resolved = new List<int>(gsub.GetActiveLookupIndices(scriptPreference, languageTag, new HashSet<string> { tag }));
                    lookupsByTag[tag] = lookupIndices = resolved;
                }

                foreach (var lookupIndex in lookupIndices)
                {
                    switch (gsub.GetResolvedLookupType(lookupIndex))
                    {
                        case 1:
                            if (gsub.GetSingleSubstitutionLookup(lookupIndex) is { } singleSub)
                                ApplySingleSubstitutionAt(singleSub, glyphs, pos);
                            break;
                        case 2:
                            // A further expansion here (unusual, but not spec-forbidden) inserts its own
                            // trailing zero-length-cluster glyphs right after `pos`, exactly like the
                            // ccmp pre-stage's own decomposition does - this loop's own ClusterLength==0
                            // skip above handles them the same way on a later iteration, so no offset
                            // bookkeeping is needed here the way a purely positional design would need.
                            if (gsub.GetMultipleSubstitutionLookup(lookupIndex) is { } multiSub)
                                ApplyMultipleSubstitutionAt(multiSub, glyphs, pos);
                            break;
                    }
                }
            }
        }

        /// <summary>The Universal Shaping Engine's "default glyph pre-processing" features.</summary>
        private static readonly IReadOnlySet<string> UsePreprocessingTags = new HashSet<string> { "locl", "ccmp", "nukt" };

        /// <summary>`akhn` belongs to the pre-processing group, but leaves ZWJ to the font.</summary>
        private static readonly IReadOnlySet<string> UseAkhandTags = new HashSet<string> { "akhn" };

        /// <summary>The Universal Shaping Engine's "standard typographic presentation" features.</summary>
        private static readonly IReadOnlySet<string> UsePresentationTags = new HashSet<string> { "abvs", "blws", "haln", "pres", "psts" };

        /// <summary>The `rphf` (Reph Form) feature tag - see <see cref="TryApplyRphf"/>.</summary>
        private static readonly IReadOnlySet<string> RphfTags = new HashSet<string> { "rphf" };

        /// <summary>The Universal Shaping Engine's "orthographic unit shaping" features.</summary>
        private static readonly IReadOnlySet<string> UseBasicFeatureTags = new HashSet<string>
        {
            "rkrf", "abvf", "blwf", "half", "pstf", "vatu", "cjct",
        };

        /// <summary>
        /// The Universal Shaping Engine up to and including its reorder (HarfBuzz's <c>hb-ot-shaper-use</c>): vowel constraints and
        /// split-vowel decomposition, syllables, the dotted circle of a broken one, then the pre-processing, `rphf` and basic
        /// features within each syllable. The presentation features run afterwards in <see cref="Shape(OpenTypeDescriptor, string, ShapeSettings)"/>'s general pass.
        /// `pref` and the topographical features are not applied: no script supported here needs them.
        /// Each glyph carries its category and syllable in a <see cref="ShapingGlyphState"/>, which the caller removes after the
        /// general pass.
        /// </summary>
        private static void ApplyUseShaping(OpenTypeDescriptor descriptor, GsubTable gsub, string text, List<PlacedGlyph> glyphs,
            IReadOnlyList<UseCategory> useCategories, string? languageTag, IReadOnlyList<string> scriptPreference, GdefTable? gdef)
        {
            // The caller's categories are one for each character, in text order.
            var categoryByClusterStart = new Dictionary<int, UseCategory>();
            for (var i = 0; i < glyphs.Count && i < useCategories.Count; i++)
                categoryByClusterStart[glyphs[i].ClusterStart] = useCategories[i];

            SetUpUseGlyphs(descriptor, text, glyphs, categoryByClusterStart);

            var scope = new LookupScope(ShapingGlyphState.GlobalMask, PerSyllable: true, AutoZwnj: true, AutoZwj: true);
            var manualZwj = scope with { AutoZwj = false };

            // One stage, in the font's lookup order.
            var preprocessing = new SortedDictionary<int, LookupScope>();
            foreach (int lookupIndex in gsub.GetActiveLookupIndices(scriptPreference, languageTag, UsePreprocessingTags))
                preprocessing[lookupIndex] = scope;
            foreach (int lookupIndex in gsub.GetActiveLookupIndices(scriptPreference, languageTag, UseAkhandTags))
                preprocessing[lookupIndex] = manualZwj;
            foreach ((int lookupIndex, LookupScope stageScope) in preprocessing)
                ApplyScopedLookup(gsub, lookupIndex, alternateIndex: 0, glyphs, gdef, stageScope);

            // rphf, tried once at each syllable's start; a glyph it substitutes is the repha (record_rphf_use).
            for (var i = 0; i < glyphs.Count; i++)
            {
                if (i > 0 && glyphs[i].State!.Syllable == glyphs[i - 1].State!.Syllable)
                    continue;
                if (TryApplyRphf(gsub, glyphs, i, gdef, languageTag, scriptPreference))
                    glyphs[i].State!.Category = (byte)UseCategory.R;
            }

            foreach (int lookupIndex in gsub.GetActiveLookupIndices(scriptPreference, languageTag, UseBasicFeatureTags))
                ApplyScopedLookup(gsub, lookupIndex, alternateIndex: 0, glyphs, gdef, manualZwj);

            var categories = new UseCategory[glyphs.Count];
            var syllables = new List<UseSyllable>();
            var start = 0;
            for (var i = 0; i < glyphs.Count; i++)
            {
                ShapingGlyphState state = glyphs[i].State!;
                var category = (UseCategory)state.Category;

                // A ligated halant is no longer a halant, and only the first glyph of a split one moves back.
                if (state.Ligated && category is UseCategory.H or UseCategory.HVM
                    || state.Multiplied && glyphs[i].ClusterLength == 0 && category is UseCategory.VPre or UseCategory.VMPre)
                {
                    category = UseCategory.O;
                }
                categories[i] = category;

                if (i + 1 == glyphs.Count || glyphs[i + 1].State!.Syllable != state.Syllable)
                {
                    syllables.Add(new UseSyllable(start, i + 1 - start, (UseSyllableType)state.SyllableType));
                    start = i + 1;
                }
            }

            UseReorderer.ReorderAll(glyphs, categories, syllables);
        }

        /// <summary>Normalizes the text as HarfBuzz does, and gives every glyph its category and syllable.</summary>
        private static void SetUpUseGlyphs(OpenTypeDescriptor descriptor, string text, List<PlacedGlyph> glyphs,
            Dictionary<int, UseCategory> categoryByClusterStart)
        {
            List<IndicChar> chars = IndicPreprocessor.Prepare(descriptor, text, glyphs);

            var categories = new UseCategory[chars.Count];
            for (var i = 0; i < chars.Count; i++)
            {
                PlacedGlyph glyph = chars[i].Glyph;

                // A part of a split vowel sign and a dotted circle are not the character the caller classified.
                categories[i] = glyph.ClusterStart < text.Length && Rune.TryGetRuneAt(text, glyph.ClusterStart, out Rune rune) && rune.Value == chars[i].Codepoint
                    && categoryByClusterStart.TryGetValue(glyph.ClusterStart, out UseCategory given)
                        ? given
                        : UseCategoryClassifier.Classify(chars[i].Codepoint);
            }

            // A ZWNJ before a mark does not end the syllable the mark belongs to, so the grammar does not see it.
            var scanned = (UseCategory[])categories.Clone();
            var markFollows = false;
            for (int i = chars.Count - 1; i >= 0; i--)
            {
                if (categories[i] == UseCategory.ZWNJ && markFollows)
                    scanned[i] = UseCategory.CGJ;
                if (categories[i] != UseCategory.CGJ)
                    markFollows = IsMark(chars[i].Codepoint);
            }

            int circle = descriptor.CharCodeToGlyphIndex(new Rune(0x25CC));

            glyphs.Clear();
            var serial = 0;
            foreach (UseSyllable syllable in UseSyllableScanner.Scan(scanned))
            {
                serial++;
                bool needsCircle = syllable.Type == UseSyllableType.BrokenCluster && circle != 0;
                for (int i = syllable.Start; i < syllable.Start + syllable.Length; i++)
                {
                    // The circle goes after a leading repha.
                    if (needsCircle && categories[i] != UseCategory.R)
                    {
                        var dotted = new PlacedGlyph(circle, chars[i].Glyph.ClusterStart, 0);
                        glyphs.Add(dotted with { State = StateOf(UseCategory.B, syllable.Type, serial, 0x25CC) });
                        needsCircle = false;
                    }
                    glyphs.Add(chars[i].Glyph with { State = StateOf(categories[i], syllable.Type, serial, chars[i].Codepoint) });
                }
            }

            static bool IsMark(int codepoint) => Rune.GetUnicodeCategory(new Rune(codepoint)) is UnicodeCategory.NonSpacingMark
                or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark;

            static ShapingGlyphState StateOf(UseCategory category, UseSyllableType type, int syllable, int codepoint) => new()
            {
                Syllable = syllable,
                SyllableType = (byte)type,
                Category = (byte)category,
                IsZwj = codepoint == 0x200D,
                IsZwnj = codepoint == 0x200C,
                IsDefaultIgnorable = UnicodeDefaultIgnorables.IsDefaultIgnorable(codepoint),
            };
        }

        /// <summary>The Khmer shaper's own "basic features", applied globally after the reorder pass -
        /// see <see cref="ApplyKhmerShaping"/>'s own remarks. <c>cfar</c> is deliberately not requested
        /// here (see <c>.claude/accepted-gaps/no-text-shaping.md</c>).</summary>
        private static readonly IReadOnlySet<string> KhmerBasicFeatureTags = new HashSet<string> { "pref", "blwf", "abvf", "pstf" };

        /// <summary>The Khmer shaper's own default glyph pre-processing tags, requested in their own
        /// stage <b>after</b> the reorder pass runs - unlike <see cref="UsePreprocessingTags"/>'s
        /// equivalent for the Universal Shaping Engine, which runs before its own reorder (see
        /// <see cref="ApplyKhmerShaping"/>'s own remarks on why Khmer's real stage order is the
        /// opposite).</summary>
        private static readonly IReadOnlySet<string> KhmerLoclCcmpTags = new HashSet<string> { "locl", "ccmp" };

        /// <summary>
        /// Applies HarfBuzz's own Khmer-specific shaper (<c>hb-ot-shaper-khmer.cc</c> - not the
        /// Universal Shaping Engine <see cref="ApplyUseShaping"/> implements; Khmer predates USE and
        /// still uses HarfBuzz's own older, script-specific "Indic" shaper family, sharing only its raw
        /// category data with USE - see <see cref="KhmerCategoryClassifier"/>'s own remarks): reorders a
        /// coeng+<see cref="KhmerCategory.Ra"/> pair and a pre-base vowel sign to each syllable's own
        /// start (<see cref="KhmerReorderer"/>), then applies the font's own default pre-processing
        /// (<c>locl</c>/<c>ccmp</c>) and basic features (<c>pref</c>/<c>blwf</c>/<c>abvf</c>/<c>pstf</c>)
        /// globally rather than per-syllable-masked - the same documented v1 simplification
        /// <see cref="ApplyUseShaping"/>'s own remarks already establish for the Universal Shaping
        /// Engine, and for the identical reason (a font's own coverage/context tables only match the
        /// sequences they're authored for, so applying globally produces the same result in practice for
        /// well-formed text).
        ///
        /// <b>Stage order is the opposite of <see cref="ApplyUseShaping"/>'s</b>: HarfBuzz's own
        /// <c>collect_features_khmer</c> registers <c>reorder_khmer</c> as a GSUB pause *before* it ever
        /// enables <c>locl</c>/<c>ccmp</c> or the basic features, so the reorder runs against the
        /// syllable's still-nominal (pre-substitution) glyphs, and <c>pref</c>/<c>blwf</c>/<c>abvf</c>/
        /// <c>pstf</c> then substitute the *already-reordered* sequence (confirmed both by reading that
        /// function and empirically: shaping KA+COENG+RO+VOWEL-SIGN-E through real HarfBuzz for a real
        /// font gives the pre-base vowel, then the <c>pref</c>-substituted coeng+Ro glyph, then the base
        /// - the vowel could only land ahead of the already-front-moved coeng+Ro pair if the reorder,
        /// not the substitution, ran first). The Universal Shaping Engine runs its own default
        /// pre-processing/basic features *before* its reorder instead (see <see cref="ApplyUseShaping"/>'s
        /// own remarks) - genuinely different staging between the two shaper families, not an
        /// inconsistency in this port.
        ///
        /// The final "other features" group (<c>pres</c>/<c>abvs</c>/<c>blws</c>/<c>psts</c>) is folded
        /// into <see cref="Shape(OpenTypeDescriptor, string, ShapeSettings)"/>'s own ordered general feature pass instead of applied here directly -
        /// see <see cref="GetActiveLookupIndices(GsubTable, ShapeSettings)"/>'s own <c>KhmerCategories</c>
        /// check - exactly mirroring how <see cref="ApplyUseShaping"/>'s own remarks describe the same
        /// choice for the Universal Shaping Engine.
        /// </summary>
        private static void ApplyKhmerShaping(GsubTable gsub, List<PlacedGlyph> glyphs, IReadOnlyList<KhmerCategory> khmerCategories,
            string? languageTag, IReadOnlyList<string> scriptPreference, GdefTable? gdef)
        {
            // Snapshot by ClusterStart, not raw position - the same technique ApplyUseShaping's own
            // categoryByClusterStart uses (see its own remarks), for the identical defense-in-depth
            // reason: correct by construction today, since Shape's own JoiningForms/UseCategories/
            // KhmerCategories pre-stages are mutually exclusive per ShapeSettings (see
            // CssBox.ResolveWordShapingFeatures's own remarks on why a word can never resolve more than
            // one), so no earlier stage in the same Shape call can have already changed glyphs' count
            // by the time this runs. Keying by each glyph's own stable ClusterStart identity rather than
            // its raw position means a future caller that ever broke that invariant would degrade a
            // misaligned glyph to KhmerCategory.Other instead of silently reordering/misclassifying the
            // wrong one.
            var categoryByClusterStart = new Dictionary<int, KhmerCategory>();
            for (var i = 0; i < glyphs.Count && i < khmerCategories.Count; i++)
                categoryByClusterStart[glyphs[i].ClusterStart] = khmerCategories[i];

            var categories = new KhmerCategory[glyphs.Count];
            for (var i = 0; i < glyphs.Count; i++)
                categories[i] = categoryByClusterStart.TryGetValue(glyphs[i].ClusterStart, out KhmerCategory category) ? category : KhmerCategory.Other;

            List<KhmerSyllable> syllables = KhmerSyllableScanner.Scan(categories);

            // Stage: reorder - runs first, against the still-nominal glyphs (see this method's own
            // remarks on why Khmer's real stage order is the opposite of ApplyUseShaping's).
            KhmerReorderer.ReorderAll(glyphs, categories, syllables);

            // Stage: default glyph pre-processing, applied globally (same rationale as
            // ApplyUseShaping's own pre-processing stage).
            foreach (int lookupIndex in gsub.GetActiveLookupIndices(scriptPreference, languageTag, KhmerLoclCcmpTags))
                ApplyLookup(gsub, lookupIndex, alternateIndex: 0, glyphs, gdef);

            // Stage: the basic features (pref/blwf/abvf/pstf) - global, same rationale.
            foreach (int lookupIndex in gsub.GetActiveLookupIndices(scriptPreference, languageTag, KhmerBasicFeatureTags))
                ApplyLookup(gsub, lookupIndex, alternateIndex: 0, glyphs, gdef);
        }

        /// <summary>
        /// Applies the font's own `rphf` feature at exactly <paramref name="start"/> - never scanning
        /// further into the run - mirroring HarfBuzz's own <c>setup_rphf_mask</c> (which masks `rphf`
        /// to a syllable's own leading up-to-3 glyphs) without needing a general OpenType-mask
        /// mechanism: since a real font's `rphf` rule only ever needs to try matching starting at one
        /// specific position (a syllable's own start), restricting the search itself to that position
        /// achieves the identical observable result with no masking infrastructure at all. Returns
        /// true if a substitution actually fired (mirroring <c>record_rphf_use</c>'s own check via
        /// HarfBuzz's <c>_hb_glyph_info_substituted</c> bit), in which case the caller retags that
        /// position's category to <see cref="UseCategory.R"/>.
        ///
        /// Only Lookup Type 1 (single) and Type 4 (ligature) are tried, matching
        /// <see cref="ApplyArabicJoiningFeatures"/>'s own identical, documented v1 scope limit - a
        /// font whose `rphf` is (unusually) implemented as a contextual/chaining lookup instead
        /// silently produces no reph.
        /// </summary>
        private static bool TryApplyRphf(GsubTable gsub, List<PlacedGlyph> glyphs, int start, GdefTable? gdef,
            string? languageTag, IReadOnlyList<string> scriptPreference)
        {
            foreach (int lookupIndex in gsub.GetActiveLookupIndices(scriptPreference, languageTag, RphfTags))
            {
                switch (gsub.GetResolvedLookupType(lookupIndex))
                {
                    case 1:
                        if (gsub.GetSingleSubstitutionLookup(lookupIndex) is { } single)
                        {
                            int before = glyphs[start].GlyphIndex;
                            ApplySingleSubstitutionAt(single, glyphs, start);
                            if (glyphs[start].GlyphIndex != before)
                                return true;
                        }
                        break;
                    case 4:
                        // A single position, so the scratch lists start null and are allocated only if a
                        // candidate ligature is actually tried - see ApplyLigatureLookup's own remarks.
                        var ligatureScratch = new LigatureMatchScratch();
                        if (gsub.GetLigatureLookup(lookupIndex) is { } ligature && ApplyLigatureAt(ligature, glyphs, start, gdef, ref ligatureScratch) > 0)
                            return true;
                        break;
                }
            }
            return false;
        }

        /// <summary>
        /// Applies one ligature lookup as a single left-to-right pass: at each position, the first
        /// matching ligature (in the font's own authored order) replaces the matched glyph span,
        /// and scanning resumes immediately after it (and any glyph skipped over by `lookupFlag`
        /// mark filtering - see <see cref="ApplyLigatureAt"/>) - matching how OpenType Lookup Type 4
        /// is specified to behave.
        /// </summary>
        // internal rather than private - see ApplyMultipleSubstitutionLookup's identical rationale
        // (here, testing the lookupFlag/GDEF mark-skip retrofit directly).
        internal static void ApplyLigatureLookup(GsubLigatureLookup lookup, List<PlacedGlyph> glyphs, GdefTable? gdef, LookupScope scope = default)
        {
            // One pair of scratch lists for the whole lookup, not a fresh pair per candidate ligature
            // per glyph position. The match walk below runs once for every position and on all but a
            // handful throws away everything it built: most positions are covered by no subtable at
            // all, and a covered one still usually fails partway through a candidate's component list.
            // They are created on the first candidate that is actually tried, so a run whose glyphs no
            // subtable covers - the common case for ccmp/locl on Latin text, which every run now
            // applies - allocates nothing here at all.
            var scratch = new LigatureMatchScratch();

            int i = 0;
            while (i < glyphs.Count)
            {
                int consumed = ApplyLigatureAt(lookup, glyphs, i, gdef, ref scratch, scope);
                i += consumed > 0 ? consumed : 1;
            }
        }

        /// <summary>
        /// The two lists <see cref="TryMatchLigature"/> fills while walking one candidate ligature's
        /// components. Held by <see cref="ApplyLigatureLookup"/> and cleared per candidate rather than
        /// reallocated, since a candidate that fails leaves nothing worth keeping. <see cref="Skipped"/>
        /// is handed to <see cref="ApplyLigatureAt"/> on a match and read there before the next call,
        /// so reuse is never observable.
        /// </summary>
        private struct LigatureMatchScratch
        {
            public List<int>? Matched;
            public List<int>? Skipped;
        }

        /// <summary>
        /// Tries to match and apply one ligature starting at <paramref name="index"/>, returning how
        /// many glyphs now occupy its former position - the merged ligature glyph, plus any glyph
        /// `lookupFlag` mark filtering skipped over while matching components (e.g. a diacritic
        /// between two ligature-forming base glyphs), which stays in the glyph stream rather than
        /// being consumed by the ligature, moved to immediately after it - or 0 if nothing matched.
        /// </summary>
        private static int ApplyLigatureAt(GsubLigatureLookup lookup, List<PlacedGlyph> glyphs, int index, GdefTable? gdef,
            ref LigatureMatchScratch scratch, LookupScope scope = default)
        {
            if (!TryMatchLigature(lookup, glyphs, index, gdef, ref scratch, scope, out PlacedGlyph merged, out int spanLength, out var skippedOffsets))
                return 0;

            if (skippedOffsets.Count == 0)
            {
                glyphs.RemoveRange(index, spanLength);
                glyphs.Insert(index, merged);
                return 1;
            }

            var skippedGlyphs = new List<PlacedGlyph>(skippedOffsets.Count);
            foreach (int offset in skippedOffsets)
                skippedGlyphs.Add(glyphs[index + offset]);

            glyphs.RemoveRange(index, spanLength);
            glyphs.Insert(index, merged);
            glyphs.InsertRange(index + 1, skippedGlyphs);

            return 1 + skippedGlyphs.Count;
        }

        private static bool TryMatchLigature(GsubLigatureLookup lookup, List<PlacedGlyph> glyphs, int index, GdefTable? gdef,
            ref LigatureMatchScratch scratch, LookupScope scope,
            out PlacedGlyph merged, out int spanLength, [NotNullWhen(true)] out List<int>? skippedOffsets)
        {
            merged = default;
            spanLength = 0;
            // Null, not an empty list: this returns false for the great majority of the positions it is
            // called on, and an allocation on that path is the whole cost being removed here. The caller
            // reads skippedOffsets only after a true, which NotNullWhen states for the compiler.
            skippedOffsets = null;
            var firstGlyph = (ushort)glyphs[index].GlyphIndex;
            CoverageTable? markFilteringSet = lookup.MarkFilteringSetIndex is { } mfsIndex ? gdef?.GetMarkGlyphSet(mfsIndex) : null;
            if (scope.IsScoped && !CanStartAt(glyphs[index], scope, lookup.LookupFlag, gdef, markFilteringSet))
                return false;

            // Indexed rather than foreach: Subtables is typed IReadOnlyList<T>, so a foreach over it
            // boxes List<T>'s struct enumerator on the heap. That is once per glyph position per
            // lookup - the single hottest count in the shaper, and now hotter still since ccmp/locl
            // apply to every run. Same change, same reason, as GposPositioner's own subtable walks.
            for (var s = 0; s < lookup.Subtables.Count; s++)
            {
                GsubLigatureSubtable subtable = lookup.Subtables[s];
                int coverageIndex = subtable.Coverage.IndexOfGlyph(firstGlyph);
                if (coverageIndex < 0 || coverageIndex >= subtable.LigatureSets.Length)
                    continue;

                foreach (GsubLigature ligature in subtable.LigatureSets[coverageIndex])
                {
                    List<int> matched = scratch.Matched ??= [];
                    List<int> skipped = scratch.Skipped ??= [];
                    matched.Clear();
                    skipped.Clear();
                    int pos = index + 1;
                    int compIdx = 0;
                    int syllable = scope.PerSyllable ? glyphs[index].State!.Syllable : 0;

                    while (compIdx < ligature.ComponentGlyphIds.Length && pos < glyphs.Count)
                    {
                        var candidate = glyphs[pos];
                        var participates = GlyphSequenceFilter.Participates(
                            (ushort)candidate.GlyphIndex, lookup.LookupFlag, gdef, markFilteringSet);
                        if (scope.IsScoped)
                        {
                            bool wanted = candidate.GlyphIndex == ligature.ComponentGlyphIds[compIdx];
                            MatchStep step = Step(candidate, participates, wanted, isContext: false, scope, syllable);
                            if (step == MatchStep.Fail)
                                break;
                            if (step == MatchStep.Skip)
                            {
                                skipped.Add(pos - index);
                                pos++;
                                continue;
                            }
                        }
                        // An unmapped hidden ignorable is stepped over so it cannot block a ligature that
                        // omits it. A mapped variation selector may instead be an explicit component in
                        // the font's rule; give that exact match priority, while still honoring GDEF
                        // filtering. A residual selector that no rule consumed is removed after shaping.
                        else if (!participates || candidate is { IsHiddenIgnorable: true, IsScriptJoiner: false }
                            && candidate.GlyphIndex != ligature.ComponentGlyphIds[compIdx])
                        {
                            skipped.Add(pos - index);
                            pos++;
                            continue;
                        }

                        if (candidate.GlyphIndex != ligature.ComponentGlyphIds[compIdx])
                            break;

                        matched.Add(pos);
                        compIdx++;
                        pos++;
                    }

                    if (compIdx != ligature.ComponentGlyphIds.Length)
                        continue;

                    spanLength = pos - index;
                    PlacedGlyph first = glyphs[index];
                    PlacedGlyph last = glyphs[matched.Count > 0 ? matched[^1] : index];

                    // Component 0 is the coverage-matched first glyph; components 1..N are each
                    // matched component's own real glyph-list position, in the same order
                    // TryMatchLigature just matched them - see PlacedGlyph.LigatureComponentClusterStarts.
                    var componentClusterStarts = new int[matched.Count + 1];
                    componentClusterStarts[0] = first.ClusterStart;
                    for (int c = 0; c < matched.Count; c++)
                        componentClusterStarts[c + 1] = glyphs[matched[c]].ClusterStart;

                    // Glyphs a shaper reordered are not in text order, so the cluster spans the earliest to the latest of them.
                    int textStart = first.ClusterStart, textEnd = first.ClusterStart + first.ClusterLength;
                    foreach (int position in matched)
                    {
                        textStart = Math.Min(textStart, glyphs[position].ClusterStart);
                        textEnd = Math.Max(textEnd, glyphs[position].ClusterStart + glyphs[position].ClusterLength);
                    }
                    textEnd = Math.Max(textEnd, last.ClusterStart + last.ClusterLength);

                    ShapingGlyphState? state = first.State;
                    if (state is not null)
                    {
                        state.Substituted = state.Ligated = true;
                        state.Multiplied = false;
                    }

                    merged = new PlacedGlyph(ligature.LigatureGlyph, textStart, textEnd - textStart,
                        LigatureComponentClusterStarts: componentClusterStarts) { State = state };
                    skippedOffsets = skipped;
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Applies one Lookup Type 8 (Reverse Chaining Context Single Substitution) lookup - the one
        /// GSUB lookup type specified to process its input glyphs end-to-start rather than
        /// start-to-end (per spec: "the input glyph sequence is processed from the end of the string
        /// to the start"), substituting each coverage-matched position whose backtrack/lookahead
        /// context also matches directly (no nested <c>SequenceLookupRecord</c>s - the substitute
        /// glyph id is read straight off <see cref="GsubReverseChainSingleSubstSubtable.SubstituteGlyphIds"/>,
        /// parallel to the matched position's own Coverage index). Reuses the same skip-aware
        /// backtrack/lookahead walk Types 5/6 use (<see cref="FindParticipatingIndices"/>), so an
        /// intervening non-participating glyph (per <paramref name="lookup"/>'s own `lookupFlag`/GDEF
        /// filtering) is skipped the same way. Never changes
        /// <paramref name="glyphs"/>'s count, so the end-to-start walk needs no index reconciliation
        /// as earlier (higher-index) positions are substituted.
        /// </summary>
        internal static void ApplyReverseChainSingleSubstitutionLookup(GsubReverseChainSingleSubstLookup lookup, List<PlacedGlyph> glyphs, GdefTable? gdef, CoverageTable? markFilteringSet, LookupScope scope = default)
        {
            for (int i = glyphs.Count - 1; i >= 0; i--)
            {
                if (scope.IsScoped && !CanStartAt(glyphs[i], scope, lookup.LookupFlag, gdef, markFilteringSet))
                    continue;

                ushort glyphId = (ushort)glyphs[i].GlyphIndex;

                for (var s = 0; s < lookup.Subtables.Count; s++)
                {
                    GsubReverseChainSingleSubstSubtable subtable = lookup.Subtables[s];
                    int coverageIndex = subtable.Coverage.IndexOfGlyph(glyphId);
                    if (coverageIndex < 0 || coverageIndex >= subtable.SubstituteGlyphIds.Length)
                        continue;

                    var backtrack = new CoverageTest(subtable.BacktrackCoverages);
                    if (FindMatches(glyphs, i - 1, -1, subtable.BacktrackCoverages.Length, lookup.LookupFlag, gdef, markFilteringSet, isContext: true, scope, i, backtrack) is null)
                        continue;

                    var lookahead = new CoverageTest(subtable.LookaheadCoverages);
                    if (FindMatches(glyphs, i + 1, +1, subtable.LookaheadCoverages.Length, lookup.LookupFlag, gdef, markFilteringSet, isContext: true, scope, i, lookahead) is null)
                        continue;

                    // GlyphIndex=null clears any stale LigatureComponentClusterStarts a `with` would
                    // otherwise carry forward from whatever this position held before - the substitute
                    // glyph is no longer the ligature merge (if any) that bookkeeping described.
                    MarkSubstituted(glyphs[i]);
                    glyphs[i] = glyphs[i] with { GlyphIndex = subtable.SubstituteGlyphIds[coverageIndex], LigatureComponentClusterStarts = null };
                    break;
                }
            }
        }

        /// <summary>
        /// Applies one single-substitution lookup as a plain 1:1 glyph swap - no glyph is ever merged
        /// or split, so unlike ligature substitution this never changes <paramref name="glyphs"/>'s
        /// count (and so never affects a shaped-glyph count taken before vs. after, e.g. letter-spacing).
        /// </summary>
        private static void ApplySingleSubstitutionLookup(GsubSingleSubstitutionLookup lookup, List<PlacedGlyph> glyphs, LookupScope scope)
        {
            for (int i = 0; i < glyphs.Count; i++)
            {
                if (!scope.IsScoped || (glyphs[i].State!.Mask & scope.Mask) != 0)
                    ApplySingleSubstitutionAt(lookup, glyphs, i);
            }
        }

        private static void ApplySingleSubstitutionAt(GsubSingleSubstitutionLookup lookup, List<PlacedGlyph> glyphs, int i)
        {
            ushort glyphId = (ushort)glyphs[i].GlyphIndex;
            for (var s = 0; s < lookup.Subtables.Count; s++)
            {
                GsubSingleSubstitutionSubtable subtable = lookup.Subtables[s];
                if (subtable.TryGetSubstitute(glyphId, out ushort substitute))
                {
                    // See ApplyReverseChainSingleSubstitutionLookup's identical comment on why
                    // LigatureComponentClusterStarts must be cleared, not merely left as-is, by `with`.
                    MarkSubstituted(glyphs[i]);
                    glyphs[i] = glyphs[i] with { GlyphIndex = substitute, LigatureComponentClusterStarts = null };
                    break;
                }
            }
        }

        /// <summary>
        /// Applies one alternate-substitution lookup as a plain 1:1 glyph swap, always picking
        /// <paramref name="alternateIndex"/> (0 = the first/default alternate) out of each covered
        /// glyph's alternate set - like single substitution, this never changes <paramref name="glyphs"/>'s
        /// count.
        /// </summary>
        private static void ApplyAlternateSubstitutionLookup(GsubAlternateSubstitutionLookup lookup, List<PlacedGlyph> glyphs, int alternateIndex,
            LookupScope scope)
        {
            for (int i = 0; i < glyphs.Count; i++)
            {
                if (!scope.IsScoped || (glyphs[i].State!.Mask & scope.Mask) != 0)
                    ApplyAlternateSubstitutionAt(lookup, glyphs, i, alternateIndex);
            }
        }

        private static void ApplyAlternateSubstitutionAt(GsubAlternateSubstitutionLookup lookup, List<PlacedGlyph> glyphs, int i, int alternateIndex)
        {
            ushort glyphId = (ushort)glyphs[i].GlyphIndex;
            for (var s = 0; s < lookup.Subtables.Count; s++)
            {
                GsubAlternateSubstitutionSubtable subtable = lookup.Subtables[s];
                if (subtable.TryGetAlternate(glyphId, alternateIndex, out ushort substitute))
                {
                    // See ApplyReverseChainSingleSubstitutionLookup's identical comment on why
                    // LigatureComponentClusterStarts must be cleared, not merely left as-is, by `with`.
                    MarkSubstituted(glyphs[i]);
                    glyphs[i] = glyphs[i] with { GlyphIndex = substitute, LigatureComponentClusterStarts = null };
                    break;
                }
            }
        }

        /// <summary>
        /// Applies one multiple-substitution lookup as a single left-to-right pass: each covered
        /// glyph expands into its Sequence's glyphs in place, and scanning resumes immediately after
        /// every inserted glyph (never re-matching one of them).
        /// </summary>
        // internal rather than private: lets tests exercise the matching/application algorithm
        // directly against a synthetic GsubTable + hand-built glyph list, without also needing to
        // control a real font's cmap (see GsubMultipleAndContextualSyntheticTests).
        internal static void ApplyMultipleSubstitutionLookup(GsubMultipleSubstitutionLookup lookup, List<PlacedGlyph> glyphs, LookupScope scope = default)
        {
            int i = 0;
            while (i < glyphs.Count)
            {
                if (scope.IsScoped && (glyphs[i].State!.Mask & scope.Mask) == 0)
                {
                    i++;
                    continue;
                }

                int inserted = ApplyMultipleSubstitutionAt(lookup, glyphs, i);
                i += inserted > 0 ? inserted : 1;
            }
        }

        /// <summary>Expands the glyph at <paramref name="i"/> in place if a subtable covers it,
        /// returning how many glyphs now occupy its former position, or 0 if nothing matched.</summary>
        private static int ApplyMultipleSubstitutionAt(GsubMultipleSubstitutionLookup lookup, List<PlacedGlyph> glyphs, int i)
        {
            ushort glyphId = (ushort)glyphs[i].GlyphIndex;
            for (var s = 0; s < lookup.Subtables.Count; s++)
            {
                GsubMultipleSubstitutionSubtable subtable = lookup.Subtables[s];
                int coverageIndex = subtable.Coverage.IndexOfGlyph(glyphId);
                if (coverageIndex < 0 || coverageIndex >= subtable.Sequences.Length)
                    continue;

                ushort[] sequence = subtable.Sequences[coverageIndex];
                if (sequence.Length == 0)
                    continue;

                PlacedGlyph original = glyphs[i];
                var expanded = new PlacedGlyph[sequence.Length];

                // The first output glyph keeps the original source-text span; every subsequent one
                // gets a zero-length span anchored at its end - so CharacterMapInfo.AddShapedText's
                // glyph-index-keyed ToUnicode map doesn't have every one of the N output glyphs
                // independently claim the whole original span (which would make PDF text extraction
                // over-copy the source character N times). Substring(x, 0) already resolves such a
                // span to "" with no special-casing needed downstream.
                ShapingGlyphState? state = original.State;
                if (state is not null)
                {
                    state.Substituted = true;
                    state.Multiplied |= sequence.Length > 1;
                }

                expanded[0] = new PlacedGlyph(sequence[0], original.ClusterStart, original.ClusterLength) { State = state };
                for (int k = 1; k < sequence.Length; k++)
                    expanded[k] = new PlacedGlyph(sequence[k], original.ClusterStart + original.ClusterLength, 0) { State = state?.Clone() };

                glyphs.RemoveAt(i);
                glyphs.InsertRange(i, expanded);
                return expanded.Length;
            }

            return 0;
        }

        /// <summary>
        /// Applies one contextual (Lookup Type 5) or chaining-context (Lookup Type 6) lookup's
        /// subtables as a single left-to-right pass over every glyph position: at each position, the
        /// first subtable (in lookup order) whose backtrack/input/lookahead pattern matches wins,
        /// its <c>SequenceLookupRecord</c>s are applied in the order given (see
        /// <see cref="ApplyMatchedLookups"/>), and scanning resumes past the matched input span
        /// (adjusted for any glyph count change a nested substitution made, and for any
        /// non-participating glyph - per <paramref name="lookupFlag"/>/GDEF - skipped over while
        /// matching). Lookup Types 5 and 6 share this one implementation since
        /// <see cref="GsubSequenceContextSubtable"/> already represents a non-chaining rule as one
        /// with empty backtrack/lookahead. The *outer* per-position walk below (which positions are
        /// even tried as a match anchor) is not itself skip-aware - only the inner backtrack/input/
        /// lookahead walk is - mirroring <see cref="ApplyLigatureLookup"/>'s own precedent.
        /// </summary>
        // internal rather than private - see ApplyMultipleSubstitutionLookup's identical rationale.
        internal static void ApplySequenceContextLookup(GsubTable gsub, IReadOnlyList<GsubSequenceContextSubtable> subtables,
            List<PlacedGlyph> glyphs, GdefTable? gdef, ushort lookupFlag, CoverageTable? markFilteringSet, LookupScope scope = default)
        {
            int i = 0;
            while (i < glyphs.Count)
            {
                if (scope.IsScoped && !CanStartAt(glyphs[i], scope, lookupFlag, gdef, markFilteringSet))
                {
                    i++;
                    continue;
                }

                int consumed = TryApplySequenceContextAt(gsub, subtables, glyphs, i, gdef, lookupFlag, markFilteringSet, depth: 0, scope);
                i += consumed > 0 ? consumed : 1;
            }
        }

        /// <summary>
        /// Tries every subtable in <paramref name="subtables"/> (in lookup order) against
        /// <paramref name="pos"/>, applying the first one that matches - the single implementation
        /// shared by a lookup's own top-level per-position walk (<see cref="ApplySequenceContextLookup"/>,
        /// always <paramref name="depth"/> 0) and a <c>SequenceLookupRecord</c> that targets another
        /// contextual/chaining-context lookup (<see cref="ApplyNestedLookup"/>'s own case 5/6, one
        /// <paramref name="depth"/> deeper) - real fonts commonly resolve a matra/consonant's final
        /// presentation form through exactly this kind of lookup-referencing-another-contextual-lookup
        /// chain (e.g. a font's own class-based `abvs` rule narrowing to a specific glyph variant only
        /// after a second, independently-classed contextual lookup narrows further - see this
        /// feature's own recent-fixes entry for a real Gujarati font that needs two levels of this to
        /// pick the correct pre-base-matra glyph), which <see cref="ApplyMatchedLookups"/>'s own
        /// <paramref name="depth"/> guard against runaway recursion already accounts for.
        /// </summary>
        private static int TryApplySequenceContextAt(GsubTable gsub, IReadOnlyList<GsubSequenceContextSubtable> subtables,
            List<PlacedGlyph> glyphs, int pos, GdefTable? gdef, ushort lookupFlag, CoverageTable? markFilteringSet, int depth,
            LookupScope scope = default)
        {
            for (var s = 0; s < subtables.Count; s++)
            {
                GsubSequenceContextSubtable subtable = subtables[s];
                if (TryMatchSequenceContext(subtable, glyphs, pos, lookupFlag, gdef, markFilteringSet, scope) is not
                    (int[] inputIndices, GsubSequenceLookupRecord[] records))
                    continue;

                // What the rule consumed ends where its last input glyph did, moved by however many glyphs its lookups added
                // or removed. Glyphs a multiple substitution added are part of it: matching them again would grow without end.
                int lastIndex = inputIndices.Length > 0 ? inputIndices[^1] : pos;
                int countBefore = glyphs.Count;
                ApplyMatchedLookups(gsub, glyphs, inputIndices, records, depth, gdef, scope);
                return Math.Max(1, lastIndex + (glyphs.Count - countBefore) - pos + 1);
            }

            return 0;
        }

        /// <summary>Real glyph-list indices of every matched input position (index 0 is always
        /// <c>pos</c> itself - the outer walk's own anchor is never skip-adjusted), or null if no
        /// rule in <paramref name="subtable"/> matches at <paramref name="pos"/>.</summary>
        private static (int[] InputIndices, GsubSequenceLookupRecord[] Records)? TryMatchSequenceContext(
            GsubSequenceContextSubtable subtable, List<PlacedGlyph> glyphs, int pos, ushort lookupFlag, GdefTable? gdef, CoverageTable? markFilteringSet,
            LookupScope scope)
        {
            switch (subtable.Format)
            {
                case GsubSequenceContextFormat.Glyph:
                {
                    if (subtable.Coverage is not { } coverage || subtable.RuleSets is not { } ruleSets)
                        return null;
                    int coverageIndex = coverage.IndexOfGlyph((ushort)glyphs[pos].GlyphIndex);
                    if (coverageIndex < 0 || coverageIndex >= ruleSets.Length)
                        return null;
                    foreach (GsubSequenceRule rule in ruleSets[coverageIndex])
                    {
                        if (TryMatchRule(rule, glyphs, pos, matchGlyph: true, null, null, null, lookupFlag, gdef, markFilteringSet, scope) is { } indices)
                            return (indices, rule.SeqLookupRecords);
                    }
                    return null;
                }

                case GsubSequenceContextFormat.Class:
                {
                    if (subtable.Coverage is not { } coverage2 || subtable.InputClassDef is not { } inputClassDef
                        || subtable.RuleSets is not { } classRuleSets)
                        return null;
                    // Format 2 still requires the first glyph to pass the subtable's own Coverage
                    // test - only its class value (via InputClassDef) selects which RuleSets entry
                    // to try.
                    if (coverage2.IndexOfGlyph((ushort)glyphs[pos].GlyphIndex) < 0)
                        return null;
                    int classValue = inputClassDef.GetClass((ushort)glyphs[pos].GlyphIndex);
                    if (classValue < 0 || classValue >= classRuleSets.Length)
                        return null;
                    foreach (GsubSequenceRule rule in classRuleSets[classValue])
                    {
                        if (TryMatchRule(rule, glyphs, pos, matchGlyph: false, inputClassDef, subtable.BacktrackClassDef, subtable.LookaheadClassDef,
                                lookupFlag, gdef, markFilteringSet, scope) is { } indices)
                            return (indices, rule.SeqLookupRecords);
                    }
                    return null;
                }

                case GsubSequenceContextFormat.Coverage:
                {
                    if (subtable.InputCoverages is not { } inputCoverages || subtable.SeqLookupRecords is not { } records)
                        return null;
                    if (TryMatchCoverageSequence(subtable.BacktrackCoverages, inputCoverages, subtable.LookaheadCoverages, glyphs, pos,
                            lookupFlag, gdef, markFilteringSet, scope) is not { } coverageIndices)
                        return null;
                    return (coverageIndices, records);
                }

                default:
                    return null;
            }
        }

        /// <summary>
        /// Matches <paramref name="rule"/> against <paramref name="glyphs"/> starting at
        /// <paramref name="pos"/> (already known to satisfy the rule's first input position via the
        /// owning subtable's own Coverage/ClassDef test), walking backtrack/input/lookahead through
        /// <see cref="FindParticipatingIndices"/> so an intervening glyph that doesn't participate
        /// under <paramref name="lookupFlag"/>/GDEF (e.g. a mark) is skipped rather than counted as
        /// its own position - mirroring <see cref="TryMatchLigature"/>'s own mark-skipping. Returns
        /// the real glyph-list index of every input position (index 0 is <paramref name="pos"/>
        /// itself), or null if the rule doesn't match.
        /// </summary>
        private static int[]? TryMatchRule(GsubSequenceRule rule, List<PlacedGlyph> glyphs, int pos, bool matchGlyph,
            ClassDefTable? inputClassDef, ClassDefTable? backtrackClassDef, ClassDefTable? lookaheadClassDef,
            ushort lookupFlag, GdefTable? gdef, CoverageTable? markFilteringSet, LookupScope scope)
        {
            // Backtrack is stored in reverse logical order: rule.Backtrack[0] is the participating
            // glyph immediately before `pos`, [1] is the one before that, and so on.
            var backtrack = new RuleTest(rule.Backtrack, matchGlyph, backtrackClassDef);
            if (FindMatches(glyphs, pos - 1, -1, rule.Backtrack.Length, lookupFlag, gdef, markFilteringSet, isContext: true, scope, pos, backtrack) is null)
                return null;

            // Input positions after the first (which the caller already matched via Coverage/ClassDef).
            var input = new RuleTest(rule.Input, matchGlyph, inputClassDef);
            if (FindMatches(glyphs, pos + 1, +1, rule.Input.Length, lookupFlag, gdef, markFilteringSet, isContext: false, scope, pos, input) is not { } restInput)
                return null;
            var inputIndices = new int[rule.Input.Length + 1];
            inputIndices[0] = pos;
            restInput.CopyTo(inputIndices, 1);

            // Lookahead begins immediately after the last matched input position, in forward logical order.
            var lookahead = new RuleTest(rule.Lookahead, matchGlyph, lookaheadClassDef);
            if (FindMatches(glyphs, inputIndices[^1] + 1, +1, rule.Lookahead.Length, lookupFlag, gdef, markFilteringSet, isContext: true, scope, pos, lookahead) is null)
                return null;

            return inputIndices;
        }

        private static bool MatchesRulePosition(int glyphIndex, ushort expected, bool matchGlyph, ClassDefTable? classDef)
            => matchGlyph ? glyphIndex == expected : classDef is not null && classDef.GetClass((ushort)glyphIndex) == expected;

        /// <summary>Walks from <paramref name="start"/> in <paramref name="direction"/> (+1/-1) over
        /// <paramref name="glyphs"/>, skipping any glyph that doesn't participate under
        /// <paramref name="lookupFlag"/>/GDEF (see <see cref="GlyphSequenceFilter.Participates"/>),
        /// collecting the real glyph-list index of each of the next <paramref name="count"/>
        /// participating glyphs found. Returns null if the walk runs off either end of
        /// <paramref name="glyphs"/> before finding all <paramref name="count"/> positions (or
        /// immediately, if <paramref name="count"/> is 0). Internal (not private) so
        /// <see cref="GposPositioner"/>'s own Type 7/8 contextual-positioning matcher can reuse this
        /// same skip-aware walk - it operates purely on <see cref="PlacedGlyph"/>/`lookupFlag`/GDEF,
        /// with nothing GSUB-specific about it.</summary>
        internal static int[]? FindParticipatingIndices(List<PlacedGlyph> glyphs, int start, int direction, int count,
            ushort lookupFlag, GdefTable? gdef, CoverageTable? markFilteringSet)
        {
            if (count == 0)
                return [];

            var result = new int[count];
            int pos = start;
            int found = 0;
            while (found < count)
            {
                if (pos < 0 || pos >= glyphs.Count)
                    return null;

                // Positioning, which is what walks this way, looks past a joiner.
                if (!glyphs[pos].IsScriptJoiner && GlyphSequenceFilter.Participates((ushort)glyphs[pos].GlyphIndex, lookupFlag, gdef, markFilteringSet))
                {
                    result[found] = pos;
                    found++;
                }

                pos += direction;
            }

            return result;
        }

        /// <summary>Format 3's per-position Coverage matching, walked the same skip-aware way as
        /// <see cref="TryMatchRule"/> (format 3 has no rule-set indirection - every position,
        /// including the first, is its own <see cref="CoverageTable"/>). Returns the real glyph-list
        /// index of every input position, or null if the sequence doesn't match.</summary>
        private static int[]? TryMatchCoverageSequence(
            CoverageTable[]? backtrack, CoverageTable[] input, CoverageTable[]? lookahead, List<PlacedGlyph> glyphs, int pos,
            ushort lookupFlag, GdefTable? gdef, CoverageTable? markFilteringSet, LookupScope scope)
        {
            backtrack ??= [];
            lookahead ??= [];

            if (FindMatches(glyphs, pos - 1, -1, backtrack.Length, lookupFlag, gdef, markFilteringSet, isContext: true, scope, pos, new CoverageTest(backtrack)) is null)
                return null;

            if (input.Length == 0 || pos >= glyphs.Count || input[0].IndexOfGlyph((ushort)glyphs[pos].GlyphIndex) < 0)
                return null;

            if (FindMatches(glyphs, pos + 1, +1, input.Length - 1, lookupFlag, gdef, markFilteringSet, isContext: false, scope, pos, new CoverageTest(input, 1)) is not { } restInput)
                return null;
            var inputIndices = new int[input.Length];
            inputIndices[0] = pos;
            restInput.CopyTo(inputIndices, 1);

            if (FindMatches(glyphs, inputIndices[^1] + 1, +1, lookahead.Length, lookupFlag, gdef, markFilteringSet, isContext: true, scope, pos, new CoverageTest(lookahead)) is null)
                return null;

            return inputIndices;
        }

        /// <summary>What the glyph matched at one position of a rule has to be.</summary>
        private interface IGlyphTest
        {
            bool Matches(int position, ushort glyph);
        }

        private readonly struct RuleTest(ushort[] expected, bool matchGlyph, ClassDefTable? classDef) : IGlyphTest
        {
            public bool Matches(int position, ushort glyph) => MatchesRulePosition(glyph, expected[position], matchGlyph, classDef);
        }

        private readonly struct CoverageTest(CoverageTable[] coverages, int first = 0) : IGlyphTest
        {
            public bool Matches(int position, ushort glyph) => coverages[first + position].IndexOfGlyph(glyph) >= 0;
        }

        private enum MatchStep { Take, Skip, Fail }

        /// <summary>
        /// HarfBuzz's <c>skipping_iterator_t::match</c> for a masked lookup: whether the glyph is this position of the rule, is
        /// stepped over, or ends the match. An invisible character is stepped over unless the rule names it; a ZWNJ is never
        /// stepped over while matching input, and a ZWJ only if the feature allows.
        /// </summary>
        private static MatchStep Step(in PlacedGlyph glyph, bool participates, bool wanted, bool isContext, LookupScope scope, int syllable)
        {
            ShapingGlyphState state = glyph.State!;
            if (scope.PerSyllable && state.Syllable != syllable)
                return MatchStep.Fail;
            if (!participates)
                return MatchStep.Skip;

            bool skippable = state is { IsDefaultIgnorable: true, Substituted: false }
                && (!state.IsZwnj || isContext && scope.AutoZwnj)
                && (!state.IsZwj || isContext || scope.AutoZwj);

            if (wanted && (isContext || (state.Mask & scope.Mask) != 0))
                return MatchStep.Take;
            return skippable ? MatchStep.Skip : MatchStep.Fail;
        }

        /// <summary>Whether a masked lookup may be tried with this glyph as its first.</summary>
        private static bool CanStartAt(in PlacedGlyph glyph, LookupScope scope, ushort lookupFlag, GdefTable? gdef, CoverageTable? markFilteringSet) =>
            (glyph.State!.Mask & scope.Mask) != 0
            && GlyphSequenceFilter.Participates((ushort)glyph.GlyphIndex, lookupFlag, gdef, markFilteringSet);

        private static void MarkSubstituted(in PlacedGlyph glyph)
        {
            if (glyph.State is { } state)
                state.Substituted = true;
        }

        /// <summary>Walks from <paramref name="start"/> in <paramref name="direction"/> over the glyphs a rule's next
        /// <paramref name="count"/> positions match, or returns null if they do not all match. <paramref name="anchor"/> is the
        /// position the rule was tried at, whose syllable a per-syllable match stays in.</summary>
        private static int[]? FindMatches<TTest>(List<PlacedGlyph> glyphs, int start, int direction, int count, ushort lookupFlag,
            GdefTable? gdef, CoverageTable? markFilteringSet, bool isContext, LookupScope scope, int anchor, TTest test)
            where TTest : struct, IGlyphTest
        {
            if (count == 0)
                return [];

            int syllable = scope.PerSyllable ? glyphs[anchor].State!.Syllable : 0;
            var result = new int[count];
            int found = 0;
            for (int pos = start; found < count; pos += direction)
            {
                if (pos < 0 || pos >= glyphs.Count)
                    return null;

                PlacedGlyph glyph = glyphs[pos];
                if (!scope.IsScoped && isContext && glyph.IsContextTransparent)
                    continue;

                bool participates = GlyphSequenceFilter.Participates((ushort)glyph.GlyphIndex, lookupFlag, gdef, markFilteringSet);
                if (!scope.IsScoped)
                {
                    if (!participates)
                        continue;
                    if (!test.Matches(found, (ushort)glyph.GlyphIndex))
                        return null;
                }
                else
                {
                    MatchStep step = Step(glyph, participates, test.Matches(found, (ushort)glyph.GlyphIndex), isContext, scope, syllable);
                    if (step == MatchStep.Fail)
                        return null;
                    if (step == MatchStep.Skip)
                        continue;
                }

                result[found++] = pos;
            }

            return result;
        }

        /// <summary>
        /// Whether a lookup would substitute exactly <paramref name="glyphs"/>, with no other glyphs around them when
        /// <paramref name="zeroContext"/> - HarfBuzz's <c>would_apply</c>, which the Indic shaper asks which forms a font has.
        /// </summary>
        internal static bool WouldSubstitute(GsubTable gsub, int lookupIndex, ReadOnlySpan<int> glyphs, bool zeroContext)
        {
            var first = (ushort)glyphs[0];
            switch (gsub.GetResolvedLookupType(lookupIndex))
            {
                case 1:
                    if (glyphs.Length == 1 && gsub.GetSingleSubstitutionLookup(lookupIndex) is { } single)
                    {
                        foreach (GsubSingleSubstitutionSubtable subtable in single.Subtables)
                        {
                            if (subtable.TryGetSubstitute(first, out _))
                                return true;
                        }
                    }
                    return false;
                case 2:
                    if (glyphs.Length == 1 && gsub.GetMultipleSubstitutionLookup(lookupIndex) is { } multiple)
                    {
                        foreach (GsubMultipleSubstitutionSubtable subtable in multiple.Subtables)
                        {
                            if (subtable.Coverage.IndexOfGlyph(first) >= 0)
                                return true;
                        }
                    }
                    return false;
                case 3:
                    if (glyphs.Length == 1 && gsub.GetAlternateSubstitutionLookup(lookupIndex) is { } alternate)
                    {
                        foreach (GsubAlternateSubstitutionSubtable subtable in alternate.Subtables)
                        {
                            if (subtable.TryGetAlternate(first, 0, out _))
                                return true;
                        }
                    }
                    return false;
                case 4:
                    if (gsub.GetLigatureLookup(lookupIndex) is { } ligatures)
                    {
                        foreach (GsubLigatureSubtable subtable in ligatures.Subtables)
                        {
                            int index = subtable.Coverage.IndexOfGlyph(first);
                            if (index < 0 || index >= subtable.LigatureSets.Length)
                                continue;
                            foreach (GsubLigature ligature in subtable.LigatureSets[index])
                            {
                                if (SequenceEquals(ligature.ComponentGlyphIds, glyphs[1..]))
                                    return true;
                            }
                        }
                    }
                    return false;
                case 5:
                    return gsub.GetContextualLookup(lookupIndex) is { } contextual && WouldMatch(contextual.Subtables, glyphs, zeroContext);
                case 6:
                    return gsub.GetChainingContextLookup(lookupIndex) is { } chaining && WouldMatch(chaining.Subtables, glyphs, zeroContext);
                default:
                    return false;
            }
        }

        private static bool SequenceEquals(ushort[] expected, ReadOnlySpan<int> glyphs)
        {
            if (expected.Length != glyphs.Length)
                return false;
            for (var i = 0; i < expected.Length; i++)
            {
                if (expected[i] != glyphs[i])
                    return false;
            }
            return true;
        }

        private static bool WouldMatch(IReadOnlyList<GsubSequenceContextSubtable> subtables, ReadOnlySpan<int> glyphs, bool zeroContext)
        {
            var first = (ushort)glyphs[0];
            foreach (GsubSequenceContextSubtable subtable in subtables)
            {
                if (subtable.Format == GsubSequenceContextFormat.Coverage)
                {
                    if (subtable.InputCoverages is not { } input || input.Length != glyphs.Length
                        || zeroContext && (subtable.BacktrackCoverages is { Length: > 0 } || subtable.LookaheadCoverages is { Length: > 0 }))
                    {
                        continue;
                    }

                    bool all = true;
                    for (var i = 0; i < input.Length && all; i++)
                        all = input[i].IndexOfGlyph((ushort)glyphs[i]) >= 0;
                    if (all)
                        return true;
                    continue;
                }

                if (subtable.Coverage is not { } coverage || subtable.RuleSets is not { } ruleSets || coverage.IndexOfGlyph(first) < 0)
                    continue;

                bool byGlyph = subtable.Format == GsubSequenceContextFormat.Glyph;
                int set = byGlyph ? coverage.IndexOfGlyph(first) : subtable.InputClassDef?.GetClass(first) ?? -1;
                if (set < 0 || set >= ruleSets.Length)
                    continue;

                foreach (GsubSequenceRule rule in ruleSets[set])
                {
                    if (rule.Input.Length != glyphs.Length - 1 || zeroContext && (rule.Backtrack.Length > 0 || rule.Lookahead.Length > 0))
                        continue;

                    bool all = true;
                    for (var i = 0; i < rule.Input.Length && all; i++)
                        all = MatchesRulePosition(glyphs[i + 1], rule.Input[i], byGlyph, subtable.InputClassDef);
                    if (all)
                        return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Applies <paramref name="records"/> (in the order given, per spec) to the glyph sequence
        /// whose matched input positions' real glyph-list indices are <paramref name="inputIndices"/>
        /// (not necessarily contiguous - a non-participating glyph, e.g. a mark, may sit between two
        /// matched input positions) - each record's <c>SequenceIndex</c> is resolved against the
        /// *current* real glyph-list index of that original input position, re-derived after every
        /// earlier record's own application, since a nested Ligature/Multiple Substitution (or a
        /// nested contextual lookup that itself nests one) changes the glyph count and shifts every
        /// later position. Returns the (possibly further-shifted) real indices, so the caller can
        /// resume scanning immediately after the last one. Nested lookup types 1/2/3/4/5/6 are all
        /// supported (see <see cref="ApplyNestedLookup"/>) - real fonts routinely resolve a matra's
        /// final presentation form through a chain of contextual lookups each narrowing by a
        /// differently-classed context (see that method's own remarks) - guarded by
        /// <paramref name="depth"/> against a pathological/adversarial font nesting indefinitely.
        /// </summary>
        private static int[] ApplyMatchedLookups(GsubTable gsub, List<PlacedGlyph> glyphs, int[] inputIndices,
            GsubSequenceLookupRecord[] records, int depth, GdefTable? gdef, LookupScope scope)
        {
            if (depth >= MaxNestedContextDepth || inputIndices.Length == 0)
                return inputIndices;

            var slotIndex = (int[])inputIndices.Clone();

            foreach (GsubSequenceLookupRecord record in records)
            {
                if (record.SequenceIndex < 0 || record.SequenceIndex >= slotIndex.Length)
                    continue;

                int realIndex = slotIndex[record.SequenceIndex];
                if (realIndex < 0 || realIndex >= glyphs.Count)
                    continue;

                int countBefore = glyphs.Count;
                ApplyNestedLookup(gsub, glyphs, realIndex, record.LookupListIndex, depth, gdef, scope);
                int delta = glyphs.Count - countBefore;

                if (delta != 0)
                {
                    for (int s = 0; s < slotIndex.Length; s++)
                    {
                        if (slotIndex[s] > realIndex)
                            slotIndex[s] += delta;
                    }
                }
            }

            return slotIndex;
        }

        /// <summary>
        /// Applies one <c>SequenceLookupRecord</c>'s own target lookup at the single matched
        /// <paramref name="position"/> it names. Lookup types 1/2/3/4 (single/multiple/alternate/
        /// ligature substitution) apply directly; types 5/6 (contextual/chaining-context
        /// substitution) recurse into <see cref="TryApplySequenceContextAt"/> at that exact position
        /// with <paramref name="depth"/> incremented - a real, spec-legal, and real-font-exercised
        /// pattern: a font can resolve one glyph's final presentation form through a *chain* of
        /// contextual lookups, each with its own independent <c>ClassDef</c> narrowing the same
        /// coverage glyph by a progressively more specific context (found via a real Noto Sans
        /// Gujarati font whose `abvs` feature needs exactly two such nested levels to pick a
        /// pre-base matra's correct contextual glyph variant - see this feature's own recent-fixes
        /// entry). Type 8 (reverse chaining) and an unresolved lookup type are not supported as a
        /// nested target - left unmodified, matching this file's existing "unsupported type is
        /// silently skipped" convention.
        /// </summary>
        private static void ApplyNestedLookup(GsubTable gsub, List<PlacedGlyph> glyphs, int position, int lookupListIndex, int depth, GdefTable? gdef,
            LookupScope scope)
        {
            switch (gsub.GetResolvedLookupType(lookupListIndex))
            {
                case 1:
                    if (gsub.GetSingleSubstitutionLookup(lookupListIndex) is { } single)
                        ApplySingleSubstitutionAt(single, glyphs, position);
                    break;
                case 2:
                    if (gsub.GetMultipleSubstitutionLookup(lookupListIndex) is { } multi)
                        ApplyMultipleSubstitutionAt(multi, glyphs, position);
                    break;
                case 3:
                    if (gsub.GetAlternateSubstitutionLookup(lookupListIndex) is { } alt)
                        ApplyAlternateSubstitutionAt(alt, glyphs, position, alternateIndex: 0);
                    break;
                case 4:
                    var nestedLigatureScratch = new LigatureMatchScratch();
                    if (gsub.GetLigatureLookup(lookupListIndex) is { } lig)
                        ApplyLigatureAt(lig, glyphs, position, gdef, ref nestedLigatureScratch, scope);
                    break;
                case 5:
                    if (gsub.GetContextualLookup(lookupListIndex) is { } nestedContextual)
                    {
                        CoverageTable? mfs = nestedContextual.MarkFilteringSetIndex is { } m ? gdef?.GetMarkGlyphSet(m) : null;
                        TryApplySequenceContextAt(gsub, nestedContextual.Subtables, glyphs, position, gdef, nestedContextual.LookupFlag, mfs, depth + 1, scope);
                    }
                    break;
                case 6:
                    if (gsub.GetChainingContextLookup(lookupListIndex) is { } nestedChaining)
                    {
                        CoverageTable? mfs = nestedChaining.MarkFilteringSetIndex is { } m ? gdef?.GetMarkGlyphSet(m) : null;
                        TryApplySequenceContextAt(gsub, nestedChaining.Subtables, glyphs, position, gdef, nestedChaining.LookupFlag, mfs, depth + 1, scope);
                    }
                    break;
                // 8, unresolved: not supported as a nested target - left unmodified.
            }
        }
    }
}
