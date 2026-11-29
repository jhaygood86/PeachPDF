using PeachPDF.Rendering;
using PeachDrawing.Core;
using PeachDrawing.PDF;
using PeachBrackets.Html;
using PeachBrackets.Html.Dom;
using PeachBrackets.MathML;
using PeachDrawing.PDF.Engine.Drawing;
using PeachPDF.Tests.TestSupport;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace PeachBrackets.Engine.Tests.Integration
{
    /// <summary>
    /// Layout-engine coverage for MathML (mirrors <c>FlexboxIntegrationTests</c>/
    /// <c>MulticolLayoutIntegrationTests</c>'s pattern): build a real <see cref="HtmlContainerInt"/>,
    /// run layout, then assert on the resulting <see cref="MathBox"/> tree's geometry - not just that
    /// layout completes without throwing.
    /// </summary>
    public class MathLayoutIntegrationTests
    {
        static string Wrap(string mathHtml) =>
            $"<html><head><style>math {{ font-family: TestMath; font-size: 20pt; }}</style></head><body>{mathHtml}</body></html>";

        static async Task<MathBox> LayoutMath(string mathHtml)
        {
            var html = Wrap(mathHtml);
            var renderContext = new HtmlRenderContext { PixelsPerPoint = 1.0 };
            await BundledFonts.RegisterFont(renderContext, BundledFonts.Math, "TestMath");
            var container = new HtmlContainerInt(renderContext);
            await container.SetHtml(html, null);

            var size = new Size(595, 842);
            container.PageSize = PeachBrackets.Utilities.Utils.ToPixels(size, 1.0);
            container.MaxSize = PeachBrackets.Utilities.Utils.ToPixels(size, 1.0);

            using var graphics = PdfCanvas.CreateMeasuring(renderContext, size);
            await container.PerformLayout(graphics);

            Assert.NotNull(container.Root);
            var mathBox = FindByTag(container.Root!, "math") as CssBoxMath;
            Assert.NotNull(mathBox);
            Assert.NotNull(mathBox!.Layout);
            return mathBox.Layout!;
        }

        static CssBox? FindByTag(CssBox box, string tag)
        {
            if (box.HtmlTag?.Name.Equals(tag, System.StringComparison.OrdinalIgnoreCase) == true)
                return box;
            foreach (var child in box.Boxes)
            {
                var found = FindByTag(child, tag);
                if (found != null) return found;
            }
            return null;
        }

        static async Task<CssBox?> CascadeMathMl(string mathHtml, string css)
        {
            var html = $"<html><head><style>{css}</style></head><body>{mathHtml}</body></html>";
            var renderContext = new HtmlRenderContext { PixelsPerPoint = 1.0 };
            var container = new HtmlContainerInt(renderContext);
            await container.SetHtml(html, null);

            // Selector matching against MathML descendants happens during the cascade (SetHtml), before
            // CssBoxMath.EnsureLayout clears them from the box tree on layout - so this deliberately
            // stops short of PerformLayout, which would make FindByTag(..., "mi") return null.
            return FindByTag(container.Root!, "mi");
        }

        [Fact]
        public async Task MathMl_TypeSelectorMatching_IsCaseSensitive()
        {
            // MathML is foreign content (XML) embedded via the same CssBox-based cascade as HTML
            // (DomParser.CascadeApplyStyles), so type-selector matching must stay case-sensitive there
            // too (Selectors 4 §6, mirrored by SVG's InlineSvg_MisCasedTypeSelector_DoesNotMatch):
            // "MI" must not match <mi>.
            var miBox = await CascadeMathMl(
                "<math><mi>x</mi></math>", "MI { color: rgb(0, 255, 0); } mi { color: rgb(0, 0, 255); }");

            Assert.NotNull(miBox);
            Assert.Equal("rgb(0, 0, 255)", miBox!.Color);
        }

        [Fact]
        public async Task MathMl_AttributeValueMatching_StaysCaseSensitiveForHtmlLegacyAttributeNames()
        {
            // `dir` is on the HTML Standard's fixed legacy-attribute list (issue #1384) that makes
            // attribute *values* ASCII case-insensitive by default - but only for elements in the HTML
            // namespace. MathML is foreign content and must stay case-sensitive regardless of the list:
            // "RTL" must not match dir="rtl".
            var miBox = await CascadeMathMl(
                "<math><mi dir=\"rtl\">x</mi></math>",
                "mi[dir=RTL] { color: rgb(0, 255, 0); } mi { color: rgb(0, 0, 255); }");

            Assert.NotNull(miBox);
            Assert.Equal("rgb(0, 0, 255)", miBox!.Color);
        }

        [Fact]
        public async Task MathMl_AttributeNameMatching_StaysCaseSensitive()
        {
            // The attribute-NAME half of the test above: MathML has no dedicated presentation-attribute
            // pass the way SVG does, so ALL of its selector matching - including the attribute-name
            // lookup that finds which value to compare, not just the value comparison itself - goes
            // through plain CssBox.GetAttribute. "DIR" must not find dir="rtl" either.
            var miBox = await CascadeMathMl(
                "<math><mi dir=\"rtl\">x</mi></math>",
                "mi[DIR=rtl] { color: rgb(0, 255, 0); } mi { color: rgb(0, 0, 255); }");

            Assert.NotNull(miBox);
            Assert.Equal("rgb(0, 0, 255)", miBox!.Color);
        }

        [Fact]
        public async Task MathWord_IsImageNotSpaces_ToStringIsMath()
        {
            var html = Wrap("<math><mi>x</mi></math>");
            var (root, _) = await LayoutMathBox(html);
            var mathBox = (CssBoxMath)FindByTag(root, "math")!;

            Assert.True(mathBox.MathWord.IsImage);
            Assert.False(mathBox.MathWord.IsSpaces);
            Assert.Equal("Math", mathBox.MathWord.ToString());
        }

        static async Task<(CssBox Root, HtmlContainerInt Container)> LayoutMathBox(string html)
        {
            var renderContext = new HtmlRenderContext { PixelsPerPoint = 1.0 };
            await BundledFonts.RegisterFont(renderContext, BundledFonts.Math, "TestMath");
            var container = new HtmlContainerInt(renderContext);
            await container.SetHtml(html, null);

            var size = new Size(595, 842);
            container.PageSize = PeachBrackets.Utilities.Utils.ToPixels(size, 1.0);
            container.MaxSize = PeachBrackets.Utilities.Utils.ToPixels(size, 1.0);

            using var graphics = PdfCanvas.CreateMeasuring(renderContext, size);
            await container.PerformLayout(graphics);

            return (container.Root!, container);
        }

        [Fact]
        public async Task SimpleIdentifier_HasPositiveSizeAndTextPaint()
        {
            var box = await LayoutMath("<math><mi>x</mi></math>");

            Assert.True(box.InlineSize > 0);
            Assert.True(box.Ascent > 0);
            Assert.Equal(MathPaintKind.Text, box.PaintKind);
            // MathML Core's mi { text-transform: math-auto } default (Appendix C.1) substitutes a
            // single-character mi's content with its Unicode "math italic" codepoint - "x" (U+0078)
            // becomes MATHEMATICAL ITALIC SMALL X (U+1D465), not the plain ASCII letter.
            Assert.Equal(char.ConvertFromUtf32(0x1D465), box.Text);
        }

        [Fact]
        public async Task Identifier_MultiCharacter_IsNotItalicized()
        {
            var box = await LayoutMath("<math><mi>exp</mi></math>");
            Assert.Equal("exp", box.Text);
        }

        [Fact]
        public async Task Identifier_MathVariantNormal_CancelsAutomaticItalic()
        {
            var box = await LayoutMath("<math><mi mathvariant=\"normal\">x</mi></math>");
            Assert.Equal("x", box.Text);
        }

        [Fact]
        public async Task NumberAndText_AreNeverItalicized()
        {
            var mn = await LayoutMath("<math><mn>1</mn></math>");
            Assert.Equal("1", mn.Text);

            var mtext = await LayoutMath("<math><mtext>a</mtext></math>");
            Assert.Equal("a", mtext.Text);
        }

        [Fact]
        public async Task Row_ConcatenatesChildrenLeftToRight()
        {
            var box = await LayoutMath("<math><mi>x</mi><mo>+</mo><mi>y</mi></math>");

            Assert.Equal(3, box.Children.Count);
            // Each child's X strictly increases - left to right layout.
            Assert.True(box.Children[0].X < box.Children[1].X);
            Assert.True(box.Children[1].X < box.Children[2].X);
            // All children share the row's own baseline (Y=0).
            Assert.All(box.Children, c => Assert.Equal(0, c.Y));
        }

        [Fact]
        public async Task Fraction_NumeratorAboveDenominator_BothCenteredOverWidestOperand()
        {
            var box = await LayoutMath("<math><mfrac><mi>a</mi><mi>bb</mi></mfrac></math>");

            // The fraction has the 1px of inline padding the user-agent sheet gives it: its own box is inside the one that holds the padding.
            box = box.Children.Single().Box;

            Assert.Equal(MathPaintKind.Rule, box.PaintKind);
            Assert.True(box.RuleHeight > 0);
            Assert.Equal(2, box.Children.Count);

            var numerator = box.Children[0];
            var denominator = box.Children[1];

            // Numerator sits above the row's own baseline (negative Y), denominator below (positive Y).
            Assert.True(numerator.Y < 0);
            Assert.True(denominator.Y > 0);

            // The denominator ("bb") is the wider operand, so the narrower numerator ("a") is
            // horizontally centered relative to it - its X offset should be positive (indented).
            Assert.True(denominator.Box.InlineSize > numerator.Box.InlineSize);
            Assert.True(numerator.X > 0);
        }

        static IEnumerable<(MathBox Box, double X)> Flatten(MathBox box, double x = 0)
        {
            yield return (box, x);
            foreach (var child in box.Children)
            {
                foreach (var inner in Flatten(child.Box, x + child.X))
                    yield return inner;
            }
        }

        [Fact]
        public async Task Fraction_WithAWidth_HasABarAsWideAsItsContentBox()
        {
            var box = await LayoutMath("<math><mfrac style='width: 100pt; padding: 0'><mspace></mspace><mspace></mspace></mfrac></math>");

            var fraction = Flatten(box).Select(f => f.Box).First(b => b.PaintKind == MathPaintKind.Rule);

            Assert.Equal(100, fraction.InlineSize, 1);
            Assert.Equal(100, fraction.RuleWidth, 1);
            Assert.Equal(0, fraction.RuleX, 1);
        }

        [Fact]
        public async Task Multiscripts_PreScriptsAreSetAgainstTheBase()
        {
            // A 60pt script and a 30pt one are in the one column before the base: the narrow one ends where the wide one does, against the base.
            var box = await LayoutMath("<math><mmultiscripts><mspace width='50pt' height='20pt'></mspace><none></none><none></none><mprescripts></mprescripts><mspace width='30pt' height='5pt'></mspace><mspace width='60pt' height='5pt'></mspace></mmultiscripts></math>");

            var leaves = Flatten(box).Where(f => f.Box.Children.Count == 0).ToList();
            var narrow = leaves.Single(f => Math.Abs(f.Box.InlineSize - 30) < 0.5);
            var wide = leaves.Single(f => Math.Abs(f.Box.InlineSize - 60) < 0.5);

            Assert.Equal(wide.X + wide.Box.InlineSize, narrow.X + narrow.Box.InlineSize, 1);
        }

        [Fact]
        public async Task Superscript_ShiftsUp_SubscriptShiftsDown()
        {
            var supBox = await LayoutMath("<math><msup><mi>x</mi><mn>2</mn></msup></math>");
            Assert.Equal(2, supBox.Children.Count);
            var supBase = supBox.Children[0];
            var sup = supBox.Children[1];
            Assert.Equal(0, supBase.Y);
            Assert.True(sup.Y < 0); // superscript raised above the baseline
            Assert.True(sup.X >= supBase.Box.InlineSize); // placed after the base

            var subBox = await LayoutMath("<math><msub><mi>x</mi><mn>1</mn></msub></math>");
            Assert.Equal(2, subBox.Children.Count);
            var sub = subBox.Children[1];
            Assert.True(sub.Y > 0); // subscript dropped below the baseline
        }

        [Fact]
        public async Task Subsup_ScriptsAreSmallerThanBase()
        {
            var box = await LayoutMath("<math><msubsup><mi>x</mi><mn>1</mn><mn>2</mn></msubsup></math>");
            Assert.Equal(3, box.Children.Count);

            var baseBox = box.Children[0].Box;
            var subBox = box.Children[1].Box;
            var supBox = box.Children[2].Box;

            // scriptlevel+1 scales the font down (ScriptPercentScaleDown), so both scripts should
            // measure smaller than the base token.
            Assert.True(subBox.Ascent + subBox.Descent < baseBox.Ascent + baseBox.Descent);
            Assert.True(supBox.Ascent + supBox.Descent < baseBox.Ascent + baseBox.Descent);
        }

        [Fact]
        public async Task Radical_ReservesSpaceForSignAndDrawsRule()
        {
            var noSqrt = await LayoutMath("<math><mi>x</mi></math>");
            var sqrt = await LayoutMath("<math><msqrt><mi>x</mi></msqrt></math>");

            Assert.Equal(MathPaintKind.Rule, sqrt.PaintKind);
            Assert.True(sqrt.RuleHeight > 0);
            // The radicand, offset right to make room for the sign, plus (when the font has one, as
            // STIX Two Math does) the radical sign glyph itself.
            Assert.True(sqrt.Children.Count is 1 or 2);
            var radicandChild = sqrt.Children.Single(c => c.X > 0);
            Assert.True(radicandChild.X > 0);
            // A radical is taller and wider than its bare radicand (sign + vertical gap reserved).
            Assert.True(sqrt.InlineSize > noSqrt.InlineSize);
            Assert.True(sqrt.Ascent > noSqrt.Ascent);
        }

        [Fact]
        public async Task Radical_SignWidth_MatchesChosenVariantsRealAdvanceWidth_NotFlatApproximation()
        {
            // At this test's 20pt font-size, a single "x" radicand's height selects STIX Two Math's
            // uni221A.s1 (glyph 1658, real hmtx advance 1041 design units - independently confirmed with
            // fontTools) for the radical sign, not the base uni221A glyph the old sizePt*0.75 flat
            // approximation had no relation to at all: 1041/1000*20 = 20.82pt, not 20*0.75 = 15pt.
            var sqrt = await LayoutMath("<math><msqrt><mi>x</mi></msqrt></math>");

            var signChild = sqrt.Children.Single(c => c.X == 0);
            Assert.Equal(MathPaintKind.Glyphs, signChild.Box.PaintKind);
            var glyph = Assert.Single(signChild.Box.Glyphs!).GlyphIndex;
            Assert.NotEqual(0, glyph);
            var font = signChild.Box.Font!;
            var advance = font.GetGlyphAdvanceWidthDesignUnits(glyph) * 20 / font.FontUnitsPerEm;
            Assert.Equal(advance, signChild.Box.InlineSize, 2);
            Assert.True(advance > 20 * 0.75, "a size variant's advance, not the flat 0.75 em approximation");
        }

        [Fact]
        public async Task Mroot_HasIndexPositionedAboveAndLeftOfRadicand()
        {
            var box = await LayoutMath("<math><mroot><mi>x</mi><mn>3</mn></mroot></math>");

            // Index + radicand (+ optional sign glyph box when the font has one - STIX Two Math does).
            Assert.True(box.Children.Count is 2 or 3);
            var index = box.Children[0];
            Assert.True(index.Y < 0); // raised above the baseline
        }

        [Fact]
        public async Task Table_ProducesGridOfPositionedCells()
        {
            var box = await LayoutMath(
                "<math><mtable><mtr><mtd><mn>1</mn></mtd><mtd><mn>0</mn></mtd></mtr>" +
                "<mtr><mtd><mn>0</mn></mtd><mtd><mn>1</mn></mtd></mtr></mtable></math>");

            // Two rows, one above the other, each a box of its own holding two cells side by side.
            Assert.Equal(2, box.Children.Count);
            Assert.Equal(2, box.Children.Select(c => c.Y).Distinct().Count());
            Assert.All(box.Children, row => Assert.Equal(2, row.Box.Children.Select(c => c.X).Distinct().Count()));
        }

        [Fact]
        public async Task StretchyFence_GrowsToMatchTallerSibling()
        {
            // A single-character fence next to a fraction should stretch taller than its own natural
            // (unstretched) size to visually enclose the fraction.
            var plain = await LayoutMath("<math><mo>(</mo></math>");
            var stretched = await LayoutMath(
                "<math><mrow><mo stretchy=\"true\">(</mo><mfrac><mi>x</mi><mi>y</mi></mfrac><mo stretchy=\"true\">)</mo></mrow></math>");

            Assert.True(stretched.Children.Count >= 3);
            var openParen = stretched.Children[0].Box;
            Assert.Equal(MathPaintKind.Glyphs, openParen.PaintKind);
            Assert.True(openParen.Ascent + openParen.Descent > plain.Ascent + plain.Descent);
        }

        [Fact]
        public async Task StretchyFence_TallerThanLargestPresizedVariant_AssemblesFromParts()
        {
            // STIX Two Math's largest pre-sized parenleft variant tops out at 3821 design units
            // (MathTableTests.Variants_VerticalConstruction_ForParenLeft...) - 3.821em, ~76pt at this
            // test's 20pt font-size. A 30-row table comfortably exceeds that, forcing the fence past
            // every pre-sized variant and into MathML Core §5.3.2's glyph-assembly construction.
            var rows = string.Concat(Enumerable.Range(0, 30).Select(_ => "<mtr><mtd><mn>1</mn></mtd></mtr>"));
            var stretched = await LayoutMath(
                $"<math><mrow><mo stretchy=\"true\">(</mo><mtable>{rows}</mtable><mo stretchy=\"true\">)</mo></mrow></math>");

            Assert.True(stretched.Children.Count >= 3);
            var openParen = stretched.Children[0].Box;
            Assert.Equal(MathPaintKind.Glyphs, openParen.PaintKind);
            // An assembled shape is drawn from more than one glyph (top/extender/bottom parts, with the
            // extender repeated as needed) - a single pre-sized variant is always exactly one glyph.
            Assert.True(openParen.Glyphs!.Count > 1);
            // Every part's Y strictly decreases (PeachPDF's Y-down convention: moving further up the
            // page) as parts are shaped bottom-to-top, so consecutive parts never land on top of each
            // other.
            var ys = openParen.Glyphs!.Select(g => g.Y).ToList();
            for (int i = 1; i < ys.Count; i++)
                Assert.True(ys[i] < ys[i - 1]);
        }

        [Fact]
        public async Task StretchyFence_InlineSize_MatchesChosenVariantsRealAdvanceWidth_NotBaseGlyphs()
        {
            // The showcase's 2x2 identity matrix: at this test's 20pt font-size, SelectVerticalVariant
            // picks STIX Two Math's parenleft.s8 (glyph 1308, real hmtx advance 542 design units) to
            // cover the table's height - not the base "(" glyph's own 357 design units. Independently
            // confirmed with fontTools (357/1000*20 = 7.14pt base vs. 542/1000*20 = 10.84pt real - the
            // reserved InlineSize before this fix always matched the smaller, wrong figure).
            var stretched = await LayoutMath(
                "<math><mrow><mo stretchy=\"true\">(</mo><mtable>" +
                "<mtr><mtd style=\"padding: 0\"><mn>1</mn></mtd><mtd style=\"padding: 0\"><mn>0</mn></mtd></mtr>" +
                "<mtr><mtd style=\"padding: 0\"><mn>0</mn></mtd><mtd style=\"padding: 0\"><mn>1</mn></mtd></mtr>" +
                "</mtable><mo stretchy=\"true\">)</mo></mrow></math>");

            Assert.True(stretched.Children.Count >= 3);
            var openParen = stretched.Children[0].Box;
            Assert.Equal(MathPaintKind.Glyphs, openParen.PaintKind);
            var glyph = Assert.Single(openParen.Glyphs!).GlyphIndex;
            var font = openParen.Font!;
            var advance = font.GetGlyphAdvanceWidthDesignUnits(glyph) * 20 / font.FontUnitsPerEm;
            Assert.Equal(advance, openParen.InlineSize, 2);
            Assert.True(advance > 357 / 1000.0 * 20, "a size variant's advance, not the base glyph's");
        }

        [Fact]
        public async Task StretchyFence_Assembled_InlineSize_UsesAssemblyPartsRealAdvanceWidth()
        {
            // Same 30-row setup as StretchyFence_TallerThanLargestPresizedVariant_AssemblesFromParts,
            // forcing the glyph-assembly path (not a single pre-sized variant). STIX Two Math's three
            // parenleft assembly parts (gids 4862/4861/4860 - top cap, extender, bottom cap) each carry
            // the same real hmtx advance, 484 design units (9.68pt @ 20pt) - independently confirmed
            // with fontTools - which is what SelectVerticalVariant's Max(...) should resolve to, still
            // wider than the base "(" glyph's own 357 units (7.14pt).
            var rows = string.Concat(Enumerable.Range(0, 30).Select(_ => "<mtr><mtd><mn>1</mn></mtd></mtr>"));
            var stretched = await LayoutMath(
                $"<math><mrow><mo stretchy=\"true\">(</mo><mtable>{rows}</mtable><mo stretchy=\"true\">)</mo></mrow></math>");

            Assert.True(stretched.Children.Count >= 3);
            var openParen = stretched.Children[0].Box;
            Assert.Equal(MathPaintKind.Glyphs, openParen.PaintKind);
            Assert.True(openParen.Glyphs!.Count > 1); // assembled, not a single pre-sized variant
            Assert.Equal(9.68, openParen.InlineSize, 2);
        }

        [Fact]
        public async Task StretchyFence_NoAssemblyData_ClampsToLargestVariantsRealAdvanceWidth()
        {
            // "/" (slash) is a real STIX Two Math glyph with pre-sized vertical variants but no
            // GlyphAssembly data at all - SelectVerticalVariant's final "nothing covers the target, use
            // the largest available" fallback (matching MathML Core §5.3.2's own last-resort clamp),
            // distinct from both the pre-sized-fit and assembled-shape branches the other StretchyFence_*
            // tests exercise. Its largest variant (slash.s4, glyph 1384) has a real hmtx advance of 1340
            // design units (26.8pt @ 20pt) - independently confirmed with fontTools.
            var rows = string.Concat(Enumerable.Range(0, 10).Select(_ => "<mtr><mtd><mn>1</mn></mtd></mtr>"));
            var stretched = await LayoutMath($"<math><mrow><mo stretchy=\"true\">/</mo><mtable>{rows}</mtable></mrow></math>");

            var slash = stretched.Children[0].Box;
            Assert.Equal(MathPaintKind.Glyphs, slash.PaintKind);
            Assert.Equal([1384], slash.Glyphs!.Select(g => g.GlyphIndex)); // clamped, not assembled
            Assert.Equal(26.8, slash.InlineSize, 2);
        }

        [Fact]
        public async Task Mpadded_WidthOverridesInlineSizeWithoutRescalingContent()
        {
            var natural = await LayoutMath("<math><mi>x</mi></math>");
            var padded = await LayoutMath("<math><mpadded width=\"5em\"><mi>x</mi></mpadded></math>");

            // 5em at this test's 20pt font-size is 100pt - the box's own reported size, independent of
            // the content's own (unrescaled, still natural-sized) width.
            Assert.Equal(100, padded.InlineSize, 3);
            Assert.Single(padded.Children);
            Assert.Equal(natural.InlineSize, padded.Children[0].Box.InlineSize, 3);
        }

        [Fact]
        public async Task Mpadded_HeightAndDepth_OverrideAscentAndDescent()
        {
            var padded = await LayoutMath("<math><mpadded height=\"1em\" depth=\"3em\"><mi>x</mi></mpadded></math>");
            Assert.Equal(20, padded.Ascent, 3);  // 1em @ 20pt
            Assert.Equal(60, padded.Descent, 3); // 3em @ 20pt
        }

        [Fact]
        public async Task Mpadded_DepthAbsent_DefaultsToTheContentsOwnDepth()
        {
            // MathML Core 3.3.6: depth's default is the content's own descent, as height's is its ascent.
            var natural = await LayoutMath("<math><mi>x</mi></math>");
            var padded = await LayoutMath("<math><mpadded height=\"1em\"><mi>x</mi></mpadded></math>");
            Assert.Equal(natural.Descent, padded.Descent, 3);
        }

        [Fact]
        public async Task Mpadded_LSpaceAndVOffset_PositionContentWithinTheBox()
        {
            var padded = await LayoutMath("<math><mpadded lspace=\"2em\" voffset=\"-1em\"><mi>x</mi></mpadded></math>");
            Assert.Single(padded.Children);
            var content = padded.Children[0];
            Assert.Equal(40, content.X, 3); // 2em @ 20pt
            Assert.Equal(20, content.Y, 3); // voffset shifts towards line-over (up); Y-down negates it
        }

        [Fact]
        public async Task Mpadded_PercentageAttribute_FallsBackToDefault_NotResolvedAsPercentOfContent()
        {
            // MathML Core §3.3.6.1: a percentage value is explicitly excluded from being "resolved" for
            // every one of width/height/depth/lspace/voffset - it falls back to that attribute's own
            // default exactly as if it were absent.
            var natural = await LayoutMath("<math><mi>x</mi></math>");
            var padded = await LayoutMath("<math><mpadded width=\"150%\"><mi>x</mi></mpadded></math>");
            Assert.Equal(natural.InlineSize, padded.InlineSize, 3);
        }

        [Fact]
        public async Task PlusSign_UsesMediumMathSpace_NotFlatThickMathSpace()
        {
            // "+" is operator-dictionary category B (mediummathspace, 4/18em) - the flat thickmathspace
            // (5/18em) approximation this replaced would have produced 100pt of gap at this test's 20pt
            // font-size instead of 80pt.
            var box = await LayoutMath("<math><mi>x</mi><mo>+</mo><mi>y</mi></math>");
            var x = box.Children[0];
            var plus = box.Children[1];
            var gap = plus.X - (x.X + x.Box.InlineSize);
            Assert.Equal(4.0 / 18 * 20, gap, 2); // mediummathspace (4/18em) at 20pt
        }

        [Fact]
        public async Task BareFenceCharacter_StretchesByDefault_WithoutExplicitStretchyAttribute()
        {
            // "(" is operator-dictionary category F: stretchy by default, per MathML Core's own dictionary
            // - an author shouldn't need to write stretchy="true"/fence="true" explicitly for it to work.
            var plain = await LayoutMath("<math><mo>(</mo></math>");
            var stretched = await LayoutMath(
                "<math><mrow><mo>(</mo><mfrac><mi>x</mi><mi>y</mi></mfrac><mo>)</mo></mrow></math>");

            var openParen = stretched.Children[0].Box;
            Assert.Equal(MathPaintKind.Glyphs, openParen.PaintKind);
            Assert.True(openParen.Ascent + openParen.Descent > plain.Ascent + plain.Descent);
        }

        [Fact]
        public async Task NoMathTable_FallsBackToApproximateConstants_WithoutThrowing()
        {
            // No font-family override - resolves to whatever default font the test environment has,
            // almost certainly with no MATH table, exercising MathMetrics' fallback path.
            var html = "<html><body><math><mfrac><mi>x</mi><mi>y</mi></mfrac></math></body></html>";
            var renderContext = new HtmlRenderContext { PixelsPerPoint = 1.0 };
            var container = new HtmlContainerInt(renderContext);
            await container.SetHtml(html, null);
            var size = new Size(595, 842);
            container.PageSize = PeachBrackets.Utilities.Utils.ToPixels(size, 1.0);
            container.MaxSize = PeachBrackets.Utilities.Utils.ToPixels(size, 1.0);
            using var graphics = PdfCanvas.CreateMeasuring(renderContext, size);
            await container.PerformLayout(graphics);

            var mathBox = FindByTag(container.Root!, "math") as CssBoxMath;
            Assert.NotNull(mathBox?.Layout);
            Assert.True(mathBox!.Layout!.InlineSize > 0);
        }

        [Fact]
        public async Task CssWidth_SmallerThanNaturalContent_SizesTheBoxWithoutRescalingContent()
        {
            var html = Wrap("<math style=\"width: 1pt\"><mfrac><mi>x</mi><mi>y</mi></mfrac></math>");
            var (root, _) = await LayoutMathBox(html);
            var mathBox = (CssBoxMath)FindByTag(root, "math")!;

            // The box itself takes the explicit (smaller-than-natural) width...
            Assert.Equal(1, mathBox.MathWord.Width, 3);
            // ...but the content laid out inside it is untouched - still its own full natural size, not
            // rescaled/shrunk to fit (per MathML Core: math is not a replaced element, so width/height
            // resize only the outer box, and content may overflow it).
            Assert.True(mathBox.Layout!.InlineSize > 1);
        }

        [Fact]
        public async Task CssWidthAndHeight_LargerThanNaturalContent_SizeTheBoxWithExtraSpace()
        {
            var html = Wrap("<math style=\"width: 500pt; height: 300pt\"><mi>x</mi></math>");
            var (root, _) = await LayoutMathBox(html);
            var mathBox = (CssBoxMath)FindByTag(root, "math")!;

            Assert.Equal(500, mathBox.MathWord.Width, 3);
            Assert.Equal(300, mathBox.MathWord.Height, 3);
            Assert.True(mathBox.Layout!.InlineSize < 500);
        }

        [Fact]
        public async Task CssHeight_Alone_OverridesOnlyThatAxis()
        {
            var natural = await LayoutMath("<math><mi>x</mi></math>");
            var html = Wrap("<math style=\"height: 200pt\"><mi>x</mi></math>");
            var (root, _) = await LayoutMathBox(html);
            var mathBox = (CssBoxMath)FindByTag(root, "math")!;

            Assert.Equal(200, mathBox.MathWord.Height, 3);
            Assert.Equal(natural.InlineSize, mathBox.MathWord.Width, 3);
        }

        [Fact]
        public async Task CssWidth_Percentage_ResolvesAgainstContainingBlock()
        {
            var html = Wrap("<div style=\"width: 400pt\"><math style=\"width: 50%\"><mi>x</mi></math></div>");
            var (root, _) = await LayoutMathBox(html);
            var mathBox = (CssBoxMath)FindByTag(root, "math")!;

            Assert.Equal(200, mathBox.MathWord.Width, 3);
        }

    

        [Fact]
        public async Task AnElementsMarginBorderAndPadding_SurroundWhatItLaidOut_AndItsRectangleIsTheBorderBox()
        {
            var html = Wrap("<math><mi>a</mi><mspace id=\"s\" width=\"20pt\" height=\"10pt\" style=\"margin: 3pt 1pt 3pt 5pt; border: 1pt solid; padding: 2pt 4pt\"/><mi>b</mi></math>");
            var renderContext = new HtmlRenderContext { PixelsPerPoint = 1.0 };
            await BundledFonts.RegisterFont(renderContext, BundledFonts.Math, "TestMath");
            var container = new HtmlContainerInt(renderContext);
            await container.SetHtml(html, null);
            var size = new Size(595, 842);
            container.PageSize = PeachBrackets.Utilities.Utils.ToPixels(size, 1.0);
            container.MaxSize = PeachBrackets.Utilities.Utils.ToPixels(size, 1.0);
            using var graphics = PdfCanvas.CreateMeasuring(renderContext, size);
            await container.PerformLayout(graphics);

            var math = (CssBoxMath)FindByTag(container.Root!, "math")!;
            var space = math.ElementBoxes.First(b => b.HtmlTag?.Name == "mspace");
            Assert.True(math.TryGetElementRect(space, out var rect));

            // The border box is the 20pt by 10pt space plus 4pt of padding and 1pt of border on each side, in each axis: 30pt wide, 15pt tall.
            Assert.Equal(20 + 2 * 4 + 2 * 1, rect.Width, 2);
            Assert.Equal(10 + 2 * 2 + 2 * 1, rect.Height, 3);

            // The margin is outside it: the formula is as wide as the two tokens and the space with its margin (5pt left, 1pt right), and the
            // space starts 5pt after the first token ends.
            var first = math.Layout!.Children[0];
            Assert.True(rect.X >= first.X + first.Box.InlineSize + 5 - 0.001, "the space's border box starts after the first token and the space's left margin");
            Assert.True(math.Layout.InlineSize >= first.Box.InlineSize + 5 + rect.Width + 1, "the formula must hold the space's margin box");
        }
    

        [Fact]
        public async Task AnEmbellishedOperator_GetsItsCoresSpacing_AroundTheWholeOfIt()
        {
            // msup(+, 2) is an embellished operator whose core is the +, an infix one here: 4/18 em of the 20pt font on each side, around the msup and not the +.
            var spaced = await LayoutMath("<math><mi>a</mi><msup><mo>+</mo><mn>2</mn></msup><mi>b</mi></math>");
            var unspaced = await LayoutMath("<math><mi>a</mi><msup><mo lspace=\"0\" rspace=\"0\">+</mo><mn>2</mn></msup><mi>b</mi></math>");
            Assert.Equal(2 * 4.0 / 18 * 20, spaced.InlineSize - unspaced.InlineSize, 1);
        }

        [Fact]
        public async Task AnOperatorsFormComesFromWhereItSits_UnlessItSaysSo()
        {
            // First of two, the minus is prefix and takes no space; told to be infix it takes 4/18 em before and after.
            var byPosition = await LayoutMath("<math><mo>-</mo><mi>x</mi></math>");
            var infix = await LayoutMath("<math><mo form=\"infix\">-</mo><mi>x</mi></math>");
            Assert.Equal(2 * 4.0 / 18 * 20, infix.InlineSize - byPosition.InlineSize, 1);
        }

        [Fact]
        public async Task ALargeOperator_IsEnlargedInDisplayStyleOnly()
        {
            var display = await LayoutMath("<math display=\"block\"><mo largeop=\"true\">\u2211</mo></math>");
            var inline = await LayoutMath("<math><mo largeop=\"true\">\u2211</mo></math>");
            // Display style takes the variant glyph tall enough for a display operator (drawn as a glyph); compact style keeps the ordinary text of it.
            static MathPaintKind Leaf(MathBox box) => box.PaintKind == MathPaintKind.None && box.Children.Count > 0 ? Leaf(box.Children[0].Box) : box.PaintKind;
            Assert.Equal(MathPaintKind.Glyphs, Leaf(display));
            Assert.Equal(MathPaintKind.Text, Leaf(inline));
        }
    

        [Fact]
        public async Task AnElementThatLaysOutAsWhatItHolds_HasItsRectangle_AndAPhantomsContentIsLaidOutButNotPainted()
        {
            var html = Wrap("<math><mstyle id=\"s\"><mi id=\"i\">x</mi></mstyle><merror id=\"e\"><mi>y</mi><mi>z</mi></merror><mphantom id=\"p\"><mi id=\"q\">wide</mi></mphantom></math>");
            var renderContext = new HtmlRenderContext { PixelsPerPoint = 1.0 };
            await BundledFonts.RegisterFont(renderContext, BundledFonts.Math, "TestMath");
            var container = new HtmlContainerInt(renderContext);
            await container.SetHtml(html, null);
            var size = new Size(595, 842);
            container.PageSize = PeachBrackets.Utilities.Utils.ToPixels(size, 1.0);
            container.MaxSize = PeachBrackets.Utilities.Utils.ToPixels(size, 1.0);
            using var graphics = PdfCanvas.CreateMeasuring(renderContext, size);
            await container.PerformLayout(graphics);

            var math = (CssBoxMath)FindByTag(container.Root!, "math")!;
            CssBox? ById(string id)
            {
                CssBox? Walk(CssBox box) => box.HtmlTag?.TryGetAttribute("id") == id ? box : box.Boxes.Select(Walk).FirstOrDefault(b => b is not null);
                return math.ElementBoxes.Select(Walk).FirstOrDefault(b => b is not null);
            }

            // mstyle and merror add no node of their own: each is the box of what it holds.
            foreach (var id in new[] { "s", "e", "p", "q" })
            {
                Assert.True(math.TryGetElementRect(ById(id)!, out var rect), id);
                Assert.True(rect.Width > 0 && rect.Height > 0, id);
            }

            math.TryGetElementRect(ById("s")!, out var styled);
            math.TryGetElementRect(ById("i")!, out var token);
            Assert.Equal(token.Width, styled.Width, 3);

            // The phantom reserves the room of its content and paints none of it.
            math.TryGetElementRect(ById("p")!, out var phantom);
            math.TryGetElementRect(ById("q")!, out var inside);
            Assert.Equal(inside.Width, phantom.Width, 3);
            Assert.True(math.Layout!.Children.Any(c => c.Box.Invisible), "the phantom must be an invisible box");
        }
    

        [Fact]
        public async Task AFractionInDisplayStyle_KeepsItsPartsAtFullSize_AndInTextStyleShrinksThem()
        {
            var single = await LayoutMath("<math display=\"block\"><mi>a</mi></math>");
            var display = await LayoutMath("<math display=\"block\"><mfrac><mi>a</mi><mi>b</mi></mfrac></math>");
            var inline = await LayoutMath("<math><mfrac><mi>a</mi><mi>b</mi></mfrac></math>");

            Assert.Equal(single.InlineSize, display.Children[0].Box.InlineSize, 3);
            Assert.True(inline.Children[0].Box.InlineSize < single.InlineSize, "in text style the numerator is a script");

            // The numerator is at least its shift constant above the baseline and the denominator its constant below, more in display style.
            Assert.True(display.Ascent + display.Descent > inline.Ascent + inline.Descent);
        }
    

        [Fact]
        public async Task ARadicalSign_IsDrawnFromTheTopOfTheVinculum_DownToWhereItReaches()
        {
            var plain = await LayoutMath("<math><mi>x</mi></math>");
            var radical = await LayoutMath("<math><msqrt><mi>x</mi></msqrt></math>");

            // The vinculum is above the radicand with its gap, and the box holds it and the sign that hangs from it.
            Assert.True(radical.RuleY < -plain.Ascent, "the vinculum must be above the radicand");
            Assert.True(radical.Ascent > -radical.RuleY, "the box reaches above the vinculum by the extra ascender");
            Assert.True(radical.Descent >= plain.Descent, "the sign reaches at least as low as the radicand");

            // The sign is one glyph, placed so its ink starts at the vinculum's top (its baseline lies below that by the ink above it).
            var sign = radical.Children.Select(c => c.Box).Single(b => b.PaintKind == MathPaintKind.Glyphs);
            Assert.Single(sign.Glyphs!);
            Assert.True(sign.Glyphs![0].Y > radical.RuleY, "the glyph's baseline is below the top of the vinculum");
        }
    

        [Fact]
        public async Task AnElementWithAFontOfItsOwn_IsSetInIt()
        {
            var inherited = await LayoutMath("<math><mrow><mn>0000</mn></mrow></math>");
            var own = await LayoutMath("<math><mrow><mn style=\"font-family: monospace\">0000</mn></mrow></math>");
            Assert.NotEqual(inherited.InlineSize, own.InlineSize, 3);
        }
    

        [Fact]
        public async Task ARightToLeftFormula_SetsItsPartsFromTheRight()
        {
            var ltr = await LayoutMath("<math><mrow><mi>x</mi><mo>+</mo><mn>12</mn></mrow></math>");
            var rtl = await LayoutMath("<math dir=\"rtl\"><mrow><mi>x</mi><mo>+</mo><mn>12</mn></mrow></math>");
            Assert.Equal(ltr.InlineSize, rtl.InlineSize, 3);

            static double[] Xs(MathBox box) => [.. Flatten(box).Where(b => b.PaintKind == MathPaintKind.Text).Select(b => b.X)];
            static IEnumerable<(MathBox Box, double X, MathPaintKind PaintKind)> Flatten(MathBox box, double x = 0)
            {
                foreach (var c in box.Children)
                {
                    foreach (var inner in Flatten(c.Box, x + c.X))
                        yield return inner;
                }

                yield return (box, x, box.PaintKind);
            }

            // The text the formula starts with is at the left in one and the right in the other.
            Assert.True(Xs(ltr).First() < Xs(ltr).Last(), string.Join(",", Xs(ltr)));
            Assert.True(Xs(rtl).First() > Xs(rtl).Last(), string.Join(",", Xs(rtl)));
        }

        [Fact]
        public async Task AnElementThatIsOnlyWhatItHolds_TakesABoxOfItsOwnWhenItAsksForOne()
        {
            var plain = await LayoutMath("<math><maction actiontype=\"statusline\"><mn>0000</mn></maction></math>");
            var padded = await LayoutMath("<math><maction actiontype=\"statusline\" style=\"padding-left: 30pt; margin-right: 10pt\"><mn>0000</mn></maction></math>");
            Assert.Equal(plain.InlineSize + 40, padded.InlineSize, 2);
        }

        [Fact]
        public async Task SizeContainment_MakesAnElementTheSizeItAsksFor_NotTheSizeOfItsContent()
        {
            var contained = await LayoutMath("<math><mrow style=\"contain: size; contain-intrinsic-inline-size: 60pt\"><mn>0000000000</mn></mrow></math>");
            Assert.Equal(60, contained.InlineSize, 2);
        }
    

        [Fact]
        public async Task ASuperscriptInTheCrampedStyle_RisesNoMoreThanInTheNormalOne()
        {
            var normal = await LayoutMath("<math><msup><mi>x</mi><mn>2</mn></msup></math>");
            var cramped = await LayoutMath("<math><msup style=\"math-shift: compact\"><mi>x</mi><mn>2</mn></msup></math>");
            Assert.True(cramped.Ascent <= normal.Ascent, $"cramped {cramped.Ascent} must not rise more than {normal.Ascent}");
        }

        [Fact]
        public async Task TheScriptsOfAnElement_TakeTheSpaceAfterScriptAfterThem()
        {
            var base_ = await LayoutMath("<math><mi>x</mi></math>");
            var scripted = await LayoutMath("<math><msup><mi>x</mi><mn>2</mn></msup></math>");
            var script = await LayoutMath("<math><mn style=\"font-size: 0.8em\">2</mn></math>");
            Assert.True(scripted.InlineSize > base_.InlineSize + script.InlineSize * 0.5, "the superscript adds its width and the space after it");
        }

        [Fact]
        public async Task ACharacterTheMathFontLacks_IsDrawnInTheFontThatHasIt()
        {
            // U+0436 is not in the math font; the text engine finds a font that has it, as it does outside a formula.
            var box = await LayoutMath("<math><mtext>xж</mtext></math>");

            var texts = new List<MathBox>();
            void Collect(MathBox b)
            {
                if (b.PaintKind == MathPaintKind.Text)
                    texts.Add(b);
                foreach (var child in b.Children)
                    Collect(child.Box);
            }

            Collect(box);
            var cyrillic = texts.Single(t => t.Text!.Contains('ж'));
            Assert.True(cyrillic.Font!.HasGlyph(new System.Text.Rune(0x0436)), "the run is drawn with a font that has the glyph");
            Assert.True(cyrillic.InlineSize > 0);
        }
    }
}
