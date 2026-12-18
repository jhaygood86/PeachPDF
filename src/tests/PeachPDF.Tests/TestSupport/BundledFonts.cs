using PeachDrawing.Text.Unicode;
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace PeachPDF.Tests.TestSupport
{
    /// <summary>
    /// Font-related tests should never depend on what fonts happen to be installed on the
    /// machine running them. These bundled, OFL-1.1-licensed assets guarantee at least one
    /// TrueType (glyf) and one OpenType (CFF) font are always available, regardless of
    /// platform or CI environment.
    ///
    /// The TTF (Source Sans 3) and OTF (Source Code Pro) intentionally come from different
    /// font families rather than being TTF/OTF flavors of the same family: PeachPDF's
    /// process-wide <c>FontFamilyCache</c> caches resolved font data keyed only by family
    /// name, so a same-named TTF and OTF loaded in the same test run would collide and one
    /// would silently shadow the other.
    ///
    /// The files themselves live in the repository-root <c>assets/fonts/</c> directory, shared
    /// with PeachPDF.TestHarness and PeachPDF.Demo.BlazorWasm; the csproj links each one into
    /// the output root, which is what these <see cref="AppContext.BaseDirectory"/> lookups find.
    /// Each font's license notice sits beside it there as a <c>.LICENSE.txt</c>.
    /// </summary>
    internal static partial class BundledFonts
    {
        internal static string Ttf => Path.Combine(AppContext.BaseDirectory, "SourceSans3-Regular.ttf");

        internal static string Otf => Path.Combine(AppContext.BaseDirectory, "SourceCodePro-Regular.otf");

        internal static string Woff2 => Path.Combine(AppContext.BaseDirectory, "Inter-Medium.woff2");

        /// <summary>
        /// A subset of the monochrome "Noto Emoji" font (see NotoEmoji-Regular.LICENSE.txt): a real
        /// TrueType font with <c>glyf</c> outlines and a cmap <b>format-12</b> subtable mapping
        /// supplementary-plane (astral) emoji codepoints such as U+1F600. Used to exercise real astral
        /// glyph resolution and rendering end to end.
        /// </summary>
        internal static string Emoji => Path.Combine(AppContext.BaseDirectory, "NotoEmoji-Regular.ttf");

        /// <summary>
        /// A subset of "Noto Sans Hebrew" (see NotoSansHebrewSubset.LICENSE.txt): the Hebrew alphabet
        /// plus common punctuation/digits - a real font covering a script <see cref="Ttf"/> (Source
        /// Sans 3, Latin-only) does not, forcing per-codepoint font-fallback resolution for Hebrew text.
        /// </summary>
        internal static string Hebrew => Path.Combine(AppContext.BaseDirectory, "NotoSansHebrewSubset.ttf");

        /// <summary>
        /// A subset of "Noto Sans Arabic" (see NotoSansArabicSubset.LICENSE.txt): BEH/YEH/TEH/ALEF/
        /// LAM/FEH (Dual- and Right-joining letters, enough to exercise every joining-type column and
        /// the lam-alef <c>rlig</c> ligature) plus common punctuation/digits/basic Latin, with every
        /// GSUB/GPOS layout feature preserved - a real font whose <c>isol</c>/<c>init</c>/<c>medi</c>/
        /// <c>fina</c>/<c>rlig</c> data can prove Arabic-family cursive joining (issue #533) actually
        /// renders joined glyphs, not just that synthetic byte-blob GSUB tables dispatch correctly.
        /// </summary>
        internal static string Arabic => Path.Combine(AppContext.BaseDirectory, "NotoSansArabicSubset.ttf");

        /// <summary>
        /// A subset of "Aref Ruqaa" (see ArefRuqaaSubset.LICENSE.txt): the same BEH/YEH/TEH/ALEF/LAM/
        /// FEH letters as <see cref="Arabic"/>, but from a font whose own Arabic joining also relies on
        /// GPOS Lookup Type 3 (Cursive Attachment) for its flowing baseline connections, layered on top
        /// of its own <c>isol</c>/<c>init</c>/<c>medi</c>/<c>fina</c> positional substitution - unlike
        /// <see cref="Arabic"/>'s font, which defines no <c>curs</c> GPOS feature at all. Used to prove
        /// <c>GposPositioner.ApplyCursiveAttachment</c> - including its <c>RIGHT_TO_LEFT</c> lookup-flag
        /// cascade direction and its own glyph-list-reversal survival - against a real font's real
        /// cursive anchors and rasterized output, not just synthetic byte-blob GPOS tables.
        /// </summary>
        internal static string ArabicCursive => Path.Combine(AppContext.BaseDirectory, "ArefRuqaaSubset.ttf");

        /// <summary>
        /// A subset of "Noto Sans Devanagari" (see NotoSansDevanagariSubset.LICENSE.txt):
        /// KA/TA/RA/SSA/HA/GA (enough consonants to form the conjunct क्ष and to exercise reph via
        /// RA+VIRAMA), VIRAMA, the two pre-base matras (vowel signs I and PRISHTHAMATRA E), a
        /// post-base matra (vowel sign AA), NUKTA, ANUSVARA, VISARGA, an independent vowel (A), plus
        /// common punctuation/digits/basic Latin, with every GSUB/GPOS layout feature preserved - a
        /// real font whose <c>nukt</c>/<c>ccmp</c>/<c>locl</c>/<c>akhn</c>/<c>rphf</c>/<c>half</c>/
        /// <c>rkrf</c>/<c>cjct</c>/<c>abvs</c>/<c>blws</c>/<c>pres</c>/<c>psts</c> data can prove
        /// Devanagari's Universal Shaping Engine syllable reordering (issue #533, Phase 5b) actually
        /// renders correctly-formed conjuncts/reph/pre-base matras, not just that synthetic
        /// byte-blob GSUB tables dispatch correctly.
        /// </summary>
        internal static string Devanagari => Path.Combine(AppContext.BaseDirectory, "NotoSansDevanagariSubset.ttf");

        /// <summary>
        /// A subset of "Noto Serif Tibetan" (see NotoSerifTibetanSubset.LICENSE.txt): KA/GA/DA/BA/RA/SA,
        /// subjoined KA/GA, vowel signs I/U/E/O and TSHEG - a real font whose abvs/blws data stacks a
        /// subjoined consonant with the letter above it (སྐ into one glyph).
        /// </summary>
        internal static string Tibetan => Path.Combine(AppContext.BaseDirectory, "NotoSerifTibetanSubset.ttf");

        /// <summary>
        /// A subset of "Noto Sans Bengali" (see NotoSansBengaliSubset.LICENSE.txt): the same
        /// consonant/matra/nukta/vowel-modifier set as <see cref="Devanagari"/>, plus Bengali's own two
        /// USE categories Devanagari never reaches: BENGALI ANJI (U+0980, Consonant Placeholder -
        /// <c>UseCategory.GB</c>) and BENGALI SANDHI MARK (U+09FE, Syllable Modifier -
        /// <c>UseCategory.FMAbv</c>) - a real font proving Bengali's Universal Shaping Engine syllable
        /// reordering (issue #533, Phase 5c) renders correctly, including the two categories this
        /// script needed beyond Devanagari's own reachable set.
        /// </summary>
        internal static string Bengali => Path.Combine(AppContext.BaseDirectory, "NotoSansBengaliSubset.ttf");

        /// <summary>
        /// A subset of "Noto Sans Gujarati" (see NotoSansGujaratiSubset.LICENSE.txt): the same
        /// consonant/matra/nukta/vowel-modifier set as <see cref="Devanagari"/> - Gujarati needs no new
        /// <c>UseCategory</c>/classifier/scanner code beyond what Devanagari already exercises
        /// (verified by enumerating every codepoint in the Gujarati block against the real UCD data -
        /// see this feature's own recent-fixes entry), so this font is what actually proves the
        /// existing pipeline shapes a second script correctly (issue #533, Phase 5c).
        /// </summary>
        internal static string Gujarati => Path.Combine(AppContext.BaseDirectory, "NotoSansGujaratiSubset.ttf");

        /// <summary>
        /// A subset of "Noto Sans Tamil" (see NotoSansTamilSubset.LICENSE.txt): KA/TA/RA/SSA/HA (SSA/HA
        /// are Grantha-origin letters Tamil borrows for Sanskrit loanwords, kept to exercise a real
        /// conjunct ligature), VIRAMA (pulli), a pre-base matra (vowel sign E), a post-base matra
        /// (vowel sign AA), ANUSVARA, AAYTHAM (Tamil's own Modifying_Letter - USE category O, unlike
        /// the other three scripts' combining-mark Visarga), an independent vowel (A) - Tamil needs no
        /// new <c>UseCategory</c>/classifier/scanner code beyond what Devanagari already exercises
        /// (verified the same way as <see cref="Gujarati"/>), so this font is what actually proves the
        /// existing pipeline shapes a third script correctly (issue #533, Phase 5c).
        /// </summary>
        internal static string Tamil => Path.Combine(AppContext.BaseDirectory, "NotoSansTamilSubset.ttf");

        /// <summary>A subset of "Noto Sans Sinhala" (see NotoSansSinhalaSubset.LICENSE.txt), with every GSUB/GPOS feature kept.</summary>
        internal static string Sinhala => Path.Combine(AppContext.BaseDirectory, "NotoSansSinhalaSubset.ttf");

        /// <summary>
        /// A subset of "Noto Sans Khmer" (see NotoSansKhmerSubset.LICENSE.txt): KA/RO/SA/NO plus the
        /// consonants the <c>dictionary_line_breaking</c> showcase's own Khmer sentence needs, COENG,
        /// four dependent vowel signs (one per reorder-relevant position - E/AE for VPre, I for VAbv, U
        /// for VBlw, AA for VPst), an independent vowel (QA), a Robatic sign (ROBAT), and Xgroup/Ygroup
        /// signs (NIKAHIT/BANTOC/TOANDAKHIAT, REAHMUK), plus common punctuation/digits/basic Latin, with
        /// every GSUB/GPOS layout feature preserved - a real font whose <c>locl</c>/<c>ccmp</c>/
        /// <c>pref</c>/<c>blwf</c>/<c>abvf</c>/<c>pstf</c>/<c>pres</c>/<c>abvs</c>/<c>blws</c>/<c>psts</c>
        /// data can prove Khmer's own (pre-Universal-Shaping-Engine) coeng/subjoined-consonant shaping
        /// (issue #1493) actually renders a coeng+RO pair reordered before the base and a coeng+other
        /// consonant subjoined in place, not just that synthetic byte-blob GSUB tables dispatch
        /// correctly.
        /// </summary>
        internal static string Khmer => Path.Combine(AppContext.BaseDirectory, "NotoSansKhmerSubset.ttf");

        /// <summary>
        /// A subset of "Noto Sans JP" (see NotoSansJPSubset.LICENSE.txt): a handful of CJK ideographs
        /// plus the full basic-Latin alphabet/digits/punctuation, all in one face - a real font covering
        /// both scripts <see cref="Ttf"/> (Source Sans 3, Latin-only) does not, so tests can embed this
        /// one font and have every character resolve to it, isolating whatever they're testing from
        /// <c>NeedsPerCodepointFont</c>'s own unrelated missing-glyph-fallback split.
        /// </summary>
        internal static string Cjk => Path.Combine(AppContext.BaseDirectory, "NotoSansJPSubset.ttf");

        /// <summary>
        /// A hand-authored fixture (public domain, see LineBreakTest.LICENSE.txt) for line breaking tests: every character it covers
        /// (ASCII, kana, and the CJK punctuation and number affixes CSS <c>line-break</c> tailors) is a square exactly one em wide, a
        /// space half an em, so a line can be sized in whole ems and no character falls back to a machine-dependent system font.
        /// Regenerate with <c>assets/fonts/generate_line_break_font.py</c>.
        /// </summary>
        internal static string LineBreak => Path.Combine(AppContext.BaseDirectory, "LineBreakTest.ttf");

        /// <summary>
        /// A hand-authored COLR <b>version 0</b> test font (public domain, see
        /// ColorTestFonts.LICENSE.txt): layered outline color glyphs backed by a CPAL palette.
        /// 'A' is a red box under a green triangle, 'B' a blue circle; 'X'/'Y'/'Z' are the plain
        /// outline layer glyphs, ' ' is empty.
        /// </summary>
        internal static string ColorV0 => Path.Combine(AppContext.BaseDirectory, "ColorTestV0.ttf");

        /// <summary>
        /// A hand-authored COLR <b>version 1</b> test font (public domain): paint graphs exercising
        /// layered solids ('A'), a linear gradient ('G'), and a translate transform ('T'), plus a
        /// single-glyph solid ('B'). Same outline/palette glyphs as <see cref="ColorV0"/>.
        /// </summary>
        internal static string ColorV1 => Path.Combine(AppContext.BaseDirectory, "ColorTestV1.ttf");

        /// <summary>
        /// A hand-authored COLR v1 test font over <b>CFF</b> outlines (public domain): a radial gradient with an inner radius
        /// ('0'), a repeating radial gradient ('1'), a linear gradient with a slanted p2 ('2'), and the Porter-Duff composites of a
        /// blue triangle (source) over a yellow box (backdrop): SRC_IN '3', DEST_IN '4', SRC_ATOP '5', DEST_OVER '6', CLEAR '7',
        /// SRC '8', DEST '9', SRC_OUT 'A', DEST_OUT 'B', XOR 'C', PLUS 'D'; 'E' is a radial gradient between circles with different centers, 'F' SRC_IN over layers under a translate, 'G' SRC_IN over a PaintColrGlyph, 'H'/'J' SRC_IN/SRC_OUT over a bare gradient, 'K' DEST_ATOP, 'L'/'M' reflecting/repeating radial gradients with an inner radius, 'N'/'O' repeating/reflecting gradients between circles with different centers. 'X'/'Y'/'Z'/'I' are the plain box, triangle, circle and inner-box outlines.
        /// </summary>
        internal static string ColorCff => Path.Combine(AppContext.BaseDirectory, "ColorTestCff.otf");

        /// <summary>Simon Cozens' <c>CBDT.otf</c> (Apache-2.0, see SimonCozensTestFonts.LICENSE.txt): a real font whose 'A' is a CBDT/CBLC format 17 PNG picture; 'B' has none.</summary>
        internal static string RealCbdt => Path.Combine(AppContext.BaseDirectory, "SimonCozensCBDT.otf");

        /// <summary>Simon Cozens' <c>CFF-and-SBIX.otf</c> (Apache-2.0, see SimonCozensTestFonts.LICENSE.txt): a real CFF font whose 'A' is an sbix <c>png </c> picture at 512, 256, 128 and 64 ppem; 'B' has none.</summary>
        internal static string RealSbix => Path.Combine(AppContext.BaseDirectory, "SimonCozensCffAndSbix.otf");

        /// <summary>
        /// A hand-authored fixture (see CcmpLigatureTest.LICENSE.txt) shaped like a modern color-emoji
        /// font in the two ways that matter to GSUB feature selection: its <b>only</b> GSUB feature is
        /// <c>ccmp</c> (no <c>liga</c>/<c>rlig</c>/<c>clig</c> at all), and it has <b>no cmap entry for
        /// U+FE0F</b>, so that variation selector resolves to <c>.notdef</c>. One Type 4 lookup ligates
        /// 'A' + 'B' into a single 'AB' glyph; the ligature never mentions U+FE0F, so "A U+FE0F B" only
        /// ligates if the shaper steps over the hidden default-ignorable while matching components.
        /// Regenerate with <c>assets/fonts/generate_ccmp_ligature_font.py</c>.
        /// </summary>
        internal static string CcmpLigature => Path.Combine(AppContext.BaseDirectory, "CcmpLigatureTest.ttf");

        /// <summary>
        /// A subset of the real COLR <b>version 1</b> build of Noto Color Emoji (see
        /// NotoColorEmojiSequences-Subset.LICENSE.txt) that keeps the font's <c>ccmp</c> feature and the
        /// glyphs multi-codepoint emoji <i>sequences</i> need — ZWJ sequences, regional-indicator pairs,
        /// tag sequences, and skin tone modifiers — whose composed glyph comes from GSUB rather than the
        /// cmap. Distinct from <see cref="ColorEmoji"/>, which covers single-codepoint color glyphs and
        /// carries <b>no GSUB at all</b>. Regenerate with
        /// <c>assets/fonts/generate_color_emoji_sequences_subset.py</c>.
        /// </summary>
        internal static string ColorEmojiSequences => Path.Combine(AppContext.BaseDirectory, "NotoColorEmojiSequences-Subset.ttf");

        /// <summary>
        /// A subset of the real COLR <b>version 1</b> build of Noto Color Emoji (see
        /// NotoColorEmoji-Subset.LICENSE.txt): color glyphs via COLR/CPAL over <c>glyf</c> outlines
        /// (gradients, transforms, compositing), covering a handful of common emoji. Used to prove the
        /// color-glyph pipeline end to end against a real production color font.
        /// </summary>
        internal static string ColorEmoji => Path.Combine(AppContext.BaseDirectory, "NotoColorEmoji-Subset.ttf");

        /// <summary>
        /// A subset of Google's "Nabla" (see NablaSubset.LICENSE.txt): a real COLR <b>version 1</b> color font
        /// with <b>7 CPAL palettes</b> (10 entries each) over <c>glyf</c> outlines, covering the letters in
        /// "PALETTE". The subset upgrades CPAL to v1 and flags palette 1 as dark- and palette 2 as
        /// light-background so <c>font-palette: light</c>/<c>dark</c> resolve to a real palette. Used to test and
        /// showcase the CSS <c>font-palette</c> property, <c>@font-palette-values</c>, and <c>palette-mix()</c>.
        /// </summary>
        internal static string Nabla => Path.Combine(AppContext.BaseDirectory, "NablaSubset.ttf");

        /// <summary>
        /// A synthetic TrueType font (CC0, see HintingGasp.LICENSE.txt): the glyphs A and B are rectangles with a small hinting program, and its
        /// <c>gasp</c> table asks for grid-fitting at 9 to 20 pixels per em and from 41 up, but not below 9 or from 21 to 40.
        /// </summary>
        internal static string Gasp => Path.Combine(AppContext.BaseDirectory, "HintingGasp.ttf");

        /// <summary>
        /// The web-platform-tests GSUB conformance font (see gsubtest-lookup3.LICENSE.txt): every
        /// feature tag (smcp/c2sc/pcap/c2pc/etc.) is implemented as a real GSUB <b>Alternate
        /// Substitution</b> (Lookup Type 3) feature - the only publicly available font found with real
        /// petite-caps/all-petite-caps data, since <see cref="Ttf"/>/<see cref="Otf"/> only cover the
        /// Lookup Type 1 (Single Substitution) path for caps. A feature's base codepoint (0xE000 +
        /// 4*index into the font's own feature table, see gsubtest-features.js) maps a "default"
        /// control glyph (glyph name <c>TAG.default</c>) plus one "altN" glyph per alternate-index
        /// value (<c>TAG.alt1</c>, <c>TAG.alt2</c>, ...) - each alt glyph's alternate set spells the
        /// literal word "PASS" only at the one alternate index it's designed to test, "FAIL" at every
        /// other index, so correct alternate-index selection is provable by codepoint alone, without
        /// needing to rasterize and read the glyph.
        /// </summary>
        internal static string GsubTestLookup3 => Path.Combine(AppContext.BaseDirectory, "gsubtest-lookup3.otf");

        /// <summary>
        /// A hand-authored fixture (see MarkFilteringSetTest.LICENSE.txt) whose Latin GPOS lookups
        /// (mark-to-base, mark-to-ligature, and a chaining context) all filter marks to the grave accent,
        /// by a mark filtering set or a mark attachment type, so the acute is a mark they must not
        /// position; its <c>khmr</c> script has a reahmuk with no advance of its own that <c>dist</c>
        /// gives one. Regenerate with
        /// <c>assets/fonts/generate_mark_filtering_set_font.py</c>.
        /// </summary>
        internal static string MarkFilteringSet => Path.Combine(AppContext.BaseDirectory, "MarkFilteringSetTest.ttf");

        /// <summary>
        /// STIX Two Math Regular (see StixTwoMath.LICENSE.txt): a real production OpenType math font
        /// with a full <c>MATH</c> table (MathConstants/MathGlyphInfo/MathVariants) - PeachPDF's default
        /// math typeface for MathML rendering, and what proves the <c>MATH</c>-table reader and the math
        /// layout/paint pipeline against real font data rather than a synthetic byte-blob table.
        /// </summary>
        internal static string Math => Path.Combine(AppContext.BaseDirectory, "StixTwoMath-Regular.ttf");

        /// <summary>
        /// A subset of ArrowType's "Recursive" (see RecursiveSubset.LICENSE.txt), specifically its
        /// "Mono Casual Static" Regular instance: a real display font with genuine numbered
        /// stylistic-set GSUB data - <c>ss01</c> (a -&gt; a.simple, a real GSUB <b>Single Substitution</b>,
        /// Lookup Type 1) and <c>ss02</c> (g -&gt; g.simple). Used to test and showcase the CSS
        /// <c>font-variant-alternates</c> property's <c>styleset()</c> function and the
        /// <c>@font-feature-values</c> at-rule end to end against a real font, rather than only against
        /// <see cref="GsubTestLookup3"/>'s synthetic PASS/FAIL conformance data.
        /// </summary>
        internal static string Recursive => Path.Combine(AppContext.BaseDirectory, "RecursiveSubset.ttf");

        /// <summary>
        /// A synthetic variable font (see VariableTest.LICENSE.txt, made by generate_variable_fixture.py) with a weight and a width axis
        /// and the tables <c>fvar</c>, <c>avar</c>, <c>gvar</c>, <c>HVAR</c> and <c>MVAR</c>; <see cref="VariableTestGolden"/> holds what
        /// fontTools' instancer makes of it at a grid of locations.
        /// </summary>
        internal static string VariableTest => Path.Combine(AppContext.BaseDirectory, "VariableTest.ttf");

        /// <summary>
        /// A synthetic variable font (see VariableSlantTest.LICENSE.txt, made by generate_variable_slant_fixture.py) with a weight axis
        /// (100 to 900), a width axis (75 to 125) and a slant axis (-15 to 0), whose glyphs are I, H and A: the stems thicken with the
        /// weight, the glyphs widen with the width and lean with the slant.
        /// </summary>
        internal static string VariableSlantTest => Path.Combine(AppContext.BaseDirectory, "VariableSlantTest.ttf");

        /// <summary>
        /// A synthetic font with an <c>SVG </c> table (see SvgTest.LICENSE.txt, made by generate_svg_glyph_fixture.py): <c>A</c> an uncompressed
        /// document that uses palette variables, <c>B</c> and <c>C</c> one compressed document (<c>B</c> fills with <c>context-fill</c>),
        /// <c>D</c> a single-glyph document with no element for it and a byte order mark, <c>E</c> a gzip bomb.
        /// </summary>
        internal static string SvgTest => Path.Combine(AppContext.BaseDirectory, "SvgTest.ttf");

        /// <summary>
        /// A synthetic variable font whose <c>GSUB</c> has <c>FeatureVariations</c> (see VariableFeatureTest.LICENSE.txt): A becomes A.heavy from
        /// weight 600, and B becomes B.heavy from weight 800.
        /// </summary>
        internal static string VariableFeatureTest => Path.Combine(AppContext.BaseDirectory, "VariableFeatureTest.ttf");

        /// <summary><see cref="VariableTest"/> without its <c>HVAR</c> table, so advances come from the phantom points of <c>gvar</c>.</summary>
        internal static string VariableTestNoHvar => Path.Combine(AppContext.BaseDirectory, "VariableTestNoHvar.ttf");

        /// <summary>The reference values for <see cref="VariableTest"/>: outlines, advances and metrics at a grid of locations.</summary>
        internal static string VariableTestGolden => Path.Combine(AppContext.BaseDirectory, "VariableTest.golden.json");

        /// <summary>
        /// A synthetic variable font with CFF2 outlines (see VariableCff2Test.LICENSE.txt, made by generate_variable_fixture.py) on a weight and a
        /// width axis: glyphs A to F, whose charstrings blend, call a local and a global subroutine, change <c>vsindex</c> and use a second Font
        /// DICT; <see cref="VariableCff2TestGolden"/> holds what fontTools' instancer draws of it at a grid of locations.
        /// </summary>
        internal static string VariableCff2Test => Path.Combine(AppContext.BaseDirectory, "VariableCff2Test.otf");

        /// <summary>The reference values for <see cref="VariableCff2Test"/>: outlines and advances at a grid of locations.</summary>
        internal static string VariableCff2TestGolden => Path.Combine(AppContext.BaseDirectory, "VariableCff2Test.golden.json");

        /// <summary>A CID-keyed CFF font in an OpenType file: the fixture whose subsetting embeds it as a bare <c>CIDFontType0C</c> stream.</summary>
        internal static string HintingCffCid => Path.Combine(AppContext.BaseDirectory, "HintingCffCid.otf");

        /// <summary>
        /// A synthetic TrueType variable font with vertical metrics (see VariableVerticalTest.LICENSE.txt, made by generate_variable_fixture.py): the
        /// advance heights follow the axes through <c>VVAR</c> and the phantom points of <c>gvar</c>, and <c>MVAR</c> varies the <c>vhea</c> ascent.
        /// </summary>
        internal static string VariableVerticalTest => Path.Combine(AppContext.BaseDirectory, "VariableVerticalTest.ttf");

        /// <summary><see cref="VariableVerticalTest"/> without its <c>VVAR</c> table, so the vertical advance has to come from the phantom points of <c>gvar</c>.</summary>
        internal static string VariableVerticalTestNoVvar => Path.Combine(AppContext.BaseDirectory, "VariableVerticalTestNoVvar.ttf");

        /// <summary>The reference values for <see cref="VariableVerticalTest"/>: vertical advances, the <c>vhea</c> ascent and the font box at a grid of locations.</summary>
        internal static string VariableVerticalTestGolden => Path.Combine(AppContext.BaseDirectory, "VariableVerticalTest.golden.json");

        /// <summary>
        /// A synthetic variable font with CFF2 outlines and vertical metrics (see VariableCff2VerticalTest.LICENSE.txt): <c>VVAR</c> varies the advance
        /// heights and, through its vertical origin mapping, the <c>VORG</c> origins.
        /// </summary>
        internal static string VariableCff2VerticalTest => Path.Combine(AppContext.BaseDirectory, "VariableCff2VerticalTest.otf");

        /// <summary>The reference values for <see cref="VariableCff2VerticalTest"/>: vertical advances, vertical origins and the font box at a grid of locations.</summary>
        internal static string VariableCff2VerticalTestGolden => Path.Combine(AppContext.BaseDirectory, "VariableCff2VerticalTest.golden.json");

        /// <summary>
        /// <see cref="VariableTest"/> with an <c>avar</c> version 2 table (see VariableAvar2Test.LICENSE.txt): the width and the weight each move by an
        /// amount that depends on the other axis; <see cref="VariableAvar2TestGolden"/> holds what fontTools' instancer draws at the locations that mapping leads to.
        /// </summary>
        internal static string VariableAvar2Test => Path.Combine(AppContext.BaseDirectory, "VariableAvar2Test.ttf");

        /// <summary>The reference values for <see cref="VariableAvar2Test"/>: outlines, advances and the normalized coordinates fontTools maps each location to.</summary>
        internal static string VariableAvar2TestGolden => Path.Combine(AppContext.BaseDirectory, "VariableAvar2Test.golden.json");

        /// <summary>
        /// A synthetic variable TrueType font with a <c>cvar</c> table (see VariableCvarTest.LICENSE.txt, made by generate_variable_cvar_fixture.py): glyph H's
        /// instructions move its top edge to control value 0, and the six control values move with the weight and the width.
        /// </summary>
        internal static string VariableCvarTest => Path.Combine(AppContext.BaseDirectory, "VariableCvarTest.ttf");

        /// <summary>The <c>cvt</c> table fontTools' instancer leaves for <see cref="VariableCvarTest"/> at a grid of locations.</summary>
        internal static string VariableCvarTestGolden => Path.Combine(AppContext.BaseDirectory, "VariableCvarTest.golden.json");

        /// <summary>
        /// A synthetic variable font whose <c>GPOS</c> varies with weight (see VariableLayoutTest.LICENSE.txt): kerning of A V and V A, a single
        /// adjustment of W and a mark-to-base anchor, with <c>VariationIndex</c> device tables and a <c>GDEF</c> item variation store.
        /// </summary>
        internal static string VariableLayoutTest => Path.Combine(AppContext.BaseDirectory, "VariableLayoutTest.ttf");

        /// <summary>What fontTools' instancer leaves in the <c>GPOS</c> of <see cref="VariableLayoutTest"/> at a grid of weights.</summary>
        internal static string VariableLayoutTestGolden => Path.Combine(AppContext.BaseDirectory, "VariableLayoutTest.golden.json");

        /// <summary>
        /// A synthetic variable colour font (see VariableColorTest.LICENSE.txt, made by generate_variable_color_fixture.py): one colour glyph for each of
        /// the variable paint formats of COLR version 1 (glyphs A to N), with variable colour lines and clip boxes, on a weight and a width axis.
        /// </summary>
        internal static string VariableColorTest => Path.Combine(AppContext.BaseDirectory, "VariableColorTest.ttf");

        /// <summary>The reference values for <see cref="VariableColorTest"/>: the numbers of every paint graph and the clip boxes at a grid of locations.</summary>
        internal static string VariableColorTestGolden => Path.Combine(AppContext.BaseDirectory, "VariableColorTest.golden.json");
        /// <summary>
        /// An inline <c>@font-face</c> rule embedding <paramref name="fontPath"/> as a base64 data URL
        /// under <paramref name="familyName"/> - for an HTML-layer (<c>LayoutHarness</c>) test whose
        /// fixture geometry is calibrated against a specific font's real metrics and so must not depend on
        /// whatever font the host OS happens to resolve a bare <c>font-family</c> keyword to (issue #956's
        /// own line-height:normal tests hit exactly this: identical fixtures passed on Windows and failed
        /// on Linux/macOS CI runners purely because they resolved to different default system fonts with
        /// different real metrics). <paramref name="mimeType"/> is <c>font/truetype</c> for <see cref="Ttf"/>
        /// or <c>font/opentype</c> for <see cref="Otf"/>.
        /// </summary>
        internal static string FontFaceRule(string fontPath, string familyName, string mimeType) =>
            $"@font-face {{ font-family: '{familyName}'; src: url('data:{mimeType};base64,{Convert.ToBase64String(File.ReadAllBytes(fontPath))}'); }}";
    }
}
