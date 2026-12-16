using PeachDrawing.Text.Unicode;
using PeachBrackets.Css;
using PeachBrackets.Html.Utils;
using System;
using System.Collections.Generic;
using System.Text;

namespace PeachBrackets.Html.Dom
{
    /// <summary>
    /// Resolves UAX#9 embedding levels for every paragraph (inline formatting context) in the box tree,
    /// before <see cref="CssBox.ParseToWords"/> runs on any of it, so word-splitting can consult the
    /// result (see <see cref="CssBox.BidiLevels"/>). Must run after <c>DomParser.CascadeApplyStyles</c>
    /// (it reads each box's resolved <c>Direction</c>/<c>UnicodeBidi</c>) and before
    /// <c>DomParser.CorrectTextBoxes</c> (the first place that calls <see cref="CssBox.ParseToWords"/>).
    /// <para>
    /// A "paragraph" is rooted at any box that is not a plain (non-replaced) <c>display: inline</c> box -
    /// a block, an inline-block/inline-table/inline-flex/inline-grid, a float, an absolutely/fixed
    /// positioned box, a replaced element (<see cref="CssBoxImage"/>/<see cref="CssBoxSvg"/>), a
    /// <see cref="CssBoxMarker"/>, or the tree root. Each one's own inline-descendant text is flattened
    /// into one logical-order string (recursing only through plain inline boxes - anything else is
    /// atomic from the surrounding paragraph's point of view and represented by one Object Replacement
    /// Character placeholder, matching UAX#9's own guidance for embedded objects), resolved once via
    /// <see cref="Bidi.Analyze"/>, and the resulting per-character levels are sliced back onto
    /// each contributing text box.
    /// </para>
    /// <para>
    /// A plain inline box (e.g. a &lt;span&gt;/&lt;bdo&gt;/&lt;bdi&gt;) whose own <c>UnicodeBidi</c> is not
    /// <c>normal</c> contributes a synthetic explicit push over its own text range, exactly as if a real
    /// LRE/RLE/LRO/RLO/LRI/RLI/FSI control character opened there and a matching PDF/PDI closed it (see
    /// <see cref="EmbeddingSpan"/>) - the CSS integration UAX#9 itself expects (CSS Writing Modes
    /// Level 3 §5.2).
    /// </para>
    /// </summary>
    internal static class CssBidiParagraphResolver
    {
        private const char ObjectReplacementCharacter = '￼';

        public static void AssignBidiLevels(CssBox box)
        {
            if (EstablishesOwnParagraph(box))
            {
                ResolveParagraph(box);
            }

            foreach (var child in box.Boxes)
            {
                // A display:none subtree (e.g. <style>/<script>/<head> under the UA stylesheet) is
                // never laid out or painted - layout already skips it via this exact check in a dozen
                // places across CssBox.cs - so resolving bidi levels for its text is pure waste. For a
                // large embedded <style>/<script> payload this waste is not incidental: it is the
                // dominant cost of parsing the document at all (see
                // .claude/recent-fixes/2026-09-12-bidi-resolver-skips-display-none-subtrees.md).
                if (child.DerivedStyle.ActualDisplay == Keywords.None) continue;

                AssignBidiLevels(child);
            }
        }

        /// <summary>
        /// Resolves <paramref name="box"/>'s own directly-set <see cref="CssBox.Text"/> (a
        /// <c>::before</c>/<c>::after</c>/<c>::marker</c>/footnote-call/footnote-marker
        /// generated-content box - see <c>CssContentEngine.ApplyContent</c>) as its own standalone
        /// paragraph. Called from every site that runs <c>ApplyContent</c> against a pseudo-element
        /// box outside <see cref="AssignBidiLevels"/>'s own whole-tree walk - both the first time
        /// (<c>DomParser.CorrectTextBoxes</c>: that walk runs *before* <c>CorrectTextBoxes</c> per its
        /// own ordering requirement, so it only ever sees the box empty and never assigns it a
        /// <see cref="CssBox.BidiLevels"/> array, leaving <see cref="CssBox.ParseToWords"/> to fall
        /// back to a uniform, wrongly-reversing level - issue #551) and on every later re-application
        /// (<c>HtmlContainerInt.ReapplyPseudoElementContent</c>/<c>ResolveTargetPageContent</c>, e.g. a
        /// <c>target-counter(_, page)</c> or <c>string()</c> value changing across a convergence
        /// round - re-resolving is required there since the box's text, and so its correct
        /// <see cref="CssBox.BidiLevels"/> array length, can genuinely change between rounds).
        /// Treating the generated text as its own independent paragraph (using this box's own resolved
        /// <c>Direction</c>/<c>UnicodeBidi</c>) is not a perfect substitute for weaving it into a
        /// shared paragraph with its element siblings - it won't cross-reorder against adjacent inline
        /// sibling text the way ordinary DOM text does - but it correctly keeps Latin/digit content
        /// left-to-right inside RTL generated content, the actual defect reported.
        /// <para>
        /// Only acts on an actual pseudo-element box (<see cref="CssBox.IsPseudoElement"/>) -
        /// <b>never</b> call this for an ordinary text box (one whose text was already present at
        /// DOM-parse time, long before <see cref="AssignBidiLevels"/>'s own tree walk ran):
        /// <see cref="AssignBidiLevels"/> already resolved every such box correctly (as part of a
        /// real, possibly cross-element, shared paragraph, honoring isolate-override pushes from
        /// ancestors like <c>&lt;bdo&gt;</c>), and re-resolving it here in isolation would discard
        /// that context - a regression, not a fix.
        /// </para>
        /// </summary>
        public static void ResolveOwnTextAsParagraph(CssBox box)
        {
            if (box.IsPseudoElement && box.Text is { Length: > 0 })
                ResolveParagraph(box);
        }

        // A display:contents element generates no box, so its content joins whichever paragraph its
        // parent's does once DomParser.FlattenDisplayContents splices it in - which happens after this
        // resolver runs. It is therefore transparent here, like a plain inline (CSS Display 3 §2.5: "as if
        // it had been replaced in the element tree by its contents"). A block-level child of it still
        // establishes its own paragraph and reaches the parent's as one placeholder, exactly as a block
        // inside an inline does.
        /// <summary>
        /// The box whose paragraph <paramref name="box"/>'s own text belongs to: the nearest ancestor-or-self that establishes one. What a text
        /// edit re-resolves, since the levels of a text box depend on the whole paragraph it is in.
        /// </summary>
        internal static CssBox ParagraphRootOf(CssBox box)
        {
            var current = box;
            while (!EstablishesOwnParagraph(current) && current.ParentBox is { } parent)
                current = parent;

            return current;
        }

        private static bool EstablishesOwnParagraph(CssBox box) =>
            box.IsRoot || box.DerivedStyle.ActualDisplay is not (Keywords.Inline or Keywords.Contents) || box is CssBoxMarker;

        private static bool ParticipatesInParentParagraph(CssBox box) =>
            box.DerivedStyle.ActualDisplay is (Keywords.Inline or Keywords.Contents) && box is not (CssBoxImage or CssBoxSvg or CssBoxMarker);

        private static void ResolveParagraph(CssBox paragraphRoot)
        {
            var text = new StringBuilder();
            var ranges = new List<(CssBox Box, int Start, int Length)>();
            var overrides = new List<EmbeddingSpan>();

            // A paragraph root can carry its own Text directly (a ::before/::after pseudo-element's
            // generated-content box, set by CssContentEngine.ApplyContent) rather than only through a
            // child text box - Flatten below only ever walks box.Boxes, so a childless paragraph root
            // with its own Text would otherwise never get appended anywhere and never receive a
            // BidiLevels array, falling back to ParseToWords' uniform-Direction-derived level and
            // getting fully reversed/mirrored even when it's plain Latin text (issue #551).
            if (paragraphRoot.Text is { Length: > 0 } rootText)
            {
                ranges.Add((paragraphRoot, 0, rootText.Length));
                text.Append(rootText);
            }

            Flatten(paragraphRoot, text, ranges, overrides);

            if (text.Length == 0) return;

            var paragraphText = text.ToString();
            var direction = paragraphRoot.UnicodeBidi.Value == UnicodeMode.Plaintext
                ? BaseDirection.Auto
                : paragraphRoot.Direction.Value == DirectionMode.Rtl
                    ? BaseDirection.Rtl
                    : BaseDirection.Ltr;

            // Plain ASCII in a left-to-right paragraph with no embedding or override - nearly every paragraph of an English document -
            // has one answer, so it is written out without running the analyses (see AssignPlainAscii).
            if (overrides.Count == 0 && direction == BaseDirection.Ltr && IsPlainAscii(paragraphText))
            {
                AssignPlainAscii(paragraphText, ranges);
                return;
            }

            var result = Bidi.Analyze(paragraphText, direction, overrides);
            var (charScripts, joiningForms, useCategories, khmerCategories) = ResolveScriptsAndJoining(paragraphText);

            foreach (var (box, start, length) in ranges)
            {
                var levels = new byte[length];
                result.Levels.AsSpan(start, length).CopyTo(levels);
                box.BidiLevels = levels;

                var scripts = new string[length];
                Array.Copy(charScripts, start, scripts, 0, length);
                box.CharScripts = scripts;

                var forms = new ArabicJoiningForm[length];
                Array.Copy(joiningForms, start, forms, 0, length);
                box.JoiningForms = forms;

                if (useCategories is not null)
                {
                    var categories = new UseCategory[length];
                    Array.Copy(useCategories, start, categories, 0, length);
                    box.UseCategories = categories;
                }

                if (khmerCategories is not null)
                {
                    var categories = new KhmerCategory[length];
                    Array.Copy(khmerCategories, start, categories, 0, length);
                    box.KhmerCategories = categories;
                }
            }
        }

        private static bool IsPlainAscii(string text)
        {
            foreach (var c in text)
            {
                if (c >= 0x80) return false;
            }

            return true;
        }

        private static bool ContainsAsciiLetter(string text)
        {
            foreach (var c in text)
            {
                if (c is >= 'a' and <= 'z' or >= 'A' and <= 'Z') return true;
            }

            return false;
        }

        /// <summary>
        /// What <see cref="Bidi.Analyze"/> and <see cref="ResolveScriptsAndJoining"/> give for ASCII text in a left-to-right paragraph
        /// with no overrides: every level 0 (no right-to-left or Arabic class exists to raise one; a European number takes the
        /// preceding strong direction, which the paragraph's own is), every character joining as <see cref="ArabicJoiningForm.None"/>,
        /// no USE or Khmer category, and one resolved script for the paragraph - Latin if it has a letter (the only script ASCII
        /// has; Common characters take the script of the letters around them) and Common if it has none. Pinned against the real
        /// analyses by <c>CssBidiParagraphResolverAsciiTests</c>.
        /// </summary>
        private static void AssignPlainAscii(string paragraphText, List<(CssBox Box, int Start, int Length)> ranges)
        {
            var script = ContainsAsciiLetter(paragraphText) ? "Latin" : "Common";

            foreach (var (box, _, length) in ranges)
            {
                box.BidiLevels = new byte[length];

                var scripts = new string[length];
                Array.Fill(scripts, script);
                box.CharScripts = scripts;

                box.JoiningForms = new ArabicJoiningForm[length];
            }
        }

        /// <summary>
        /// The Unicode <c>Script</c> property values <c>UseCategoryClassifier</c> is scoped to
        /// (see its own remarks) - a run resolving to one of these is the only case
        /// <see cref="ResolveScriptsAndJoining"/> ever classifies/allocates USE categories for.
        /// </summary>
        private static readonly HashSet<string> UseShapedScripts = ["Devanagari", "Bengali", "Gujarati", "Tamil", "Sinhala"];

        // The other Indic scripts, which the engine shapes from their script tag alone and need only to be kept out of joining.
        private static readonly HashSet<string> OtherIndicScripts = ["Gurmukhi", "Kannada", "Malayalam", "Oriya", "Telugu"];

        /// <summary>
        /// The Unicode <c>Script</c> property value HarfBuzz's own (pre-Universal-Shaping-Engine)
        /// Khmer shaper covers - the only case <see cref="ResolveScriptsAndJoining"/> ever classifies/
        /// allocates <see cref="KhmerCategory"/> values for. Kept separate from
        /// <see cref="UseShapedScripts"/> since Khmer is a genuinely different shaping model, not a
        /// fifth Universal-Shaping-Engine script - see <see cref="KhmerCategory"/>'s own remarks.
        /// </summary>
        private static readonly HashSet<string> KhmerShapedScripts = ["Khmer"];

        /// <summary>
        /// Resolves <paramref name="paragraphText"/>'s per-character Unicode <c>Script</c> (already
        /// run-resolved against surrounding text, see <see cref="Scripts"/>), Arabic-family
        /// <see cref="ArabicJoiningForm"/>, and (when the paragraph contains any text in one of
        /// <see cref="UseShapedScripts"/>) per-character <see cref="UseCategory"/>, all indexed by
        /// UTF-16 offset (matching <see cref="Bidi.Analyze"/>'s own <c>Levels</c> array) rather
        /// than by codepoint/Rune - <see cref="Scripts"/>/<c>ArabicShapingTable</c>/
        /// <c>ArabicJoiningShaper</c>/<c>UseCategoryClassifier</c> all operate
        /// per-codepoint, so a codepoint's resolved value is duplicated across both UTF-16 units of a
        /// surrogate pair here, the same "one value per source character, computed once" convention
        /// <see cref="CssBox.CharScripts"/>/<see cref="CssBox.JoiningForms"/>/
        /// <see cref="CssBox.UseCategories"/> share with <see cref="CssBox.BidiLevels"/>.
        /// <c>ArabicJoiningShaper.Resolve</c> runs unconditionally over the whole paragraph
        /// regardless of script - a codepoint outside every Arabic-family joining block already
        /// resolves to <see cref="ArabicJoiningType.U"/> (Non-Joining) in
        /// <c>ArabicShapingTable</c>, so this is a correct no-op for ordinary text, not a wasted
        /// computation guarded by a check that would cost nearly as much itself.
        /// <c>UseCategoryClassifier</c> is different: unlike <see cref="ArabicJoiningType.U"/>,
        /// <see cref="UseCategory.O"/> is a real, meaningfully-processed category (not an inert "skip
        /// this codepoint" sentinel), so running it unconditionally over every document would activate
        /// syllable scanning/reordering for every word ever laid out, not just ones in
        /// <see cref="UseShapedScripts"/> - the per-codepoint result is only classified (and the whole
        /// per-paragraph array only allocated at all) when <paramref name="paragraphText"/> contains at
        /// least one codepoint scripted to one of <see cref="UseShapedScripts"/>; a codepoint outside
        /// all four that happens to share a paragraph with such text gets the inert
        /// <see cref="UseCategory.O"/> placeholder instead, exactly like a non-joining script's
        /// codepoint already does in <see cref="ArabicJoiningForm"/>'s own None value.
        /// </summary>
        private static (string[] Scripts, ArabicJoiningForm[] Forms, UseCategory[]? UseCategories, KhmerCategory[]? KhmerCategories) ResolveScriptsAndJoining(string paragraphText)
        {
            var length = paragraphText.Length;
            var codepoints = new List<int>(length);
            var codepointIndexOfChar = new int[length];

            var i = 0;
            while (i < length)
            {
                Rune.DecodeFromUtf16(paragraphText.AsSpan(i), out var rune, out var consumed);
                var codepointIndex = codepoints.Count;
                codepoints.Add(rune.Value);
                for (var k = 0; k < consumed; k++)
                    codepointIndexOfChar[i + k] = codepointIndex;
                i += consumed;
            }

            var rawScripts = new string[codepoints.Count];
            for (var c = 0; c < codepoints.Count; c++)
                rawScripts[c] = Scripts.Of(codepoints[c]);
            var resolvedScripts = Scripts.ResolveLooked(rawScripts);

            var joiningForms = ArabicJoining.Resolve(codepoints);

            // See this method's own remarks on why, unlike ArabicJoiningShaper, this only classifies
            // (and only allocates at all) when the paragraph actually contains text in one of
            // UseShapedScripts.
            UseCategory[]? useCategories = null;
            KhmerCategory[]? khmerCategories = null;
            for (var c = 0; c < resolvedScripts.Count; c++)
            {
                bool use = UseShapedScripts.Contains(resolvedScripts[c]);
                bool khmer = !use && KhmerShapedScripts.Contains(resolvedScripts[c]);

                // A ZWJ has an Arabic joining form wherever it is, and a word with any joining form is not given these scripts'
                // categories: their own shaper is what reads the joiner there, as HarfBuzz's choice of shaper by script does.
                if (use || khmer || OtherIndicScripts.Contains(resolvedScripts[c]))
                    joiningForms[c] = ArabicJoiningForm.None;

                if (use)
                {
                    useCategories ??= new UseCategory[codepoints.Count];
                    useCategories[c] = UniversalShaping.Classify(codepoints[c]);
                }
                else if (khmer)
                {
                    khmerCategories ??= new KhmerCategory[codepoints.Count];
                    khmerCategories[c] = KhmerShaping.Classify(codepoints[c]);
                }
            }

            var charScripts = new string[length];
            var charJoiningForms = new ArabicJoiningForm[length];
            var charUseCategories = useCategories is not null ? new UseCategory[length] : null;
            var charKhmerCategories = khmerCategories is not null ? new KhmerCategory[length] : null;
            for (var c = 0; c < length; c++)
            {
                var codepointIndex = codepointIndexOfChar[c];
                charScripts[c] = resolvedScripts[codepointIndex];
                charJoiningForms[c] = joiningForms[codepointIndex];
                if (charUseCategories is not null)
                    charUseCategories[c] = useCategories![codepointIndex];
                if (charKhmerCategories is not null)
                    charKhmerCategories[c] = khmerCategories![codepointIndex];
            }

            return (charScripts, charJoiningForms, charUseCategories, charKhmerCategories);
        }

        private static void Flatten(
            CssBox box, StringBuilder text, List<(CssBox, int, int)> ranges, List<EmbeddingSpan> overrides)
        {
            // A MathML token's text held on its element (CssBox.ForeignText) is the paragraph content its text box was.
            if (box.ForeignText is { Length: > 0 } foreignText)
            {
                ranges.Add((box, text.Length, foreignText.Length));
                text.Append(foreignText);
            }

            foreach (var child in box.Boxes)
            {
                // Same reasoning as AssignBidiLevels's own recursion guard - a display:none child
                // contributes nothing to the rendered paragraph, not even an object-replacement
                // placeholder (it has no box in the rendered tree at all, unlike a genuinely atomic
                // inline replaced element).
                if (child.DerivedStyle.ActualDisplay == Keywords.None) continue;

                if (child.Text is { Length: > 0 } childText)
                {
                    var start = text.Length;
                    text.Append(childText);
                    ranges.Add((child, start, childText.Length));
                }
                else if (child.Text is not null)
                {
                    // An empty text box (e.g. between two tags with nothing between them) contributes
                    // nothing to the paragraph and needs no level array of its own.
                }
                else if (ParticipatesInParentParagraph(child))
                {
                    // unicode-bidi's embed/isolate/override act on an inline box (CSS Writing Modes 4 §2.2:
                    // "no effect on boxes that are not inline"); a display:contents element has none, so its
                    // own unicode-bidi contributes no push. Its direction still reaches its children through
                    // inheritance, which the cascade already resolved.
                    IReadOnlyList<ExplicitPush> pushes = child.DerivedStyle.ActualDisplay == Keywords.Contents
                        ? []
                        : CssUnicodeBidiMapping.MapToPushes(child.UnicodeBidi.Value, child.Direction.Value);

                    if (pushes.Count == 0)
                    {
                        Flatten(child, text, ranges, overrides);
                    }
                    else
                    {
                        var start = text.Length;

                        // Recorded before recursing so this box's own override(s) can be inserted here -
                        // ahead of any overrides a nested box contributes while sharing the same Start (a
                        // nested box with no preceding sibling text of its own) - rather than appended
                        // after recursion returns, which would put a child's override before its
                        // parent's for any index the two happen to share. Bidi.Analyze pushes
                        // overrides sharing a start in list order and (deliberately) pops overrides
                        // sharing an end in the reverse order, so outer-to-inner list order is what makes
                        // both same-index nesting and a multi-push box's own two pushes resolve correctly.
                        var insertAt = overrides.Count;
                        Flatten(child, text, ranges, overrides);
                        var length = text.Length - start;

                        if (length > 0)
                        {
                            for (var i = 0; i < pushes.Count; i++)
                                overrides.Insert(insertAt + i, new EmbeddingSpan(start, length, pushes[i]));
                        }
                    }
                }
                else
                {
                    // Atomic inline content from this paragraph's point of view (a replaced element, an
                    // inline-block/float/positioned box, a marker) - opaque to this resolution (it gets
                    // its own, separate paragraph when the outer AssignBidiLevels walk reaches it) but
                    // still occupies a place in this paragraph's text, per UAX#9's own recommendation to
                    // treat an embedded object as one U+FFFC OBJECT REPLACEMENT CHARACTER (Bidi_Class ON).
                    text.Append(ObjectReplacementCharacter);
                }
            }
        }

    }
}
