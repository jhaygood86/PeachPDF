using PeachPDF.Rendering;
using PeachDrawing.PDF;
using PeachBrackets.Html.Dom;
using PeachPDF.Tests.TestSupport;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace PeachBrackets.Engine.Tests.Html.Core.Paint
{
    /// <summary>
    /// Paint-order coverage for MathML (per CLAUDE.md's painting-changes testing convention: assert
    /// the actual sequence of <c>Canvas</c> calls, not just that painting completes or that some
    /// token shows up in the final PDF).
    /// </summary>
    public class MathPaintTests
    {
        static string Wrap(string mathHtml) =>
            $"<html><head><style>math {{ font-family: TestMath; }}</style></head><body style='margin:0'>{mathHtml}</body></html>";

        static Task RegisterMathFont(HtmlRenderContext renderContext) =>
            BundledFonts.RegisterFont(renderContext, BundledFonts.Math, "TestMath");

        [Fact]
        public async Task Fraction_DrawsRuleBetweenNumeratorAndDenominatorTokenDraws()
        {
            var html = Wrap("<math><mfrac><mn>1</mn><mn>2</mn></mfrac></math>");

            var (root, container) = await LayoutHarness.LayoutAsync(html, configureRenderContext: RegisterMathFont);
            Assert.NotNull(LayoutHarness.Descendants(root).FirstOrDefault(b => b is CssBoxMath));

            var renderContext = new HtmlRenderContext();
            var recording = new RecordingGraphics(renderContext);
            FragmentPaintHarness.PaintPage(container, recording);

            var kinds = recording.Log.Where(op => op.Kind is PaintOpKind.FillRect or PaintOpKind.DrawString).ToList();

            // Exactly one fraction bar (a filled rectangle) and two token draws (numerator "1",
            // denominator "2") - the fixture has no other content that would paint either kind.
            // MathRenderer paints a box's own paint data (here, the fraction's rule) before recursing
            // into its children (numerator, then denominator) - so the rule draws first.
            var ruleIndex = kinds.FindIndex(op => op.Kind == PaintOpKind.FillRect);
            var stringIndices = kinds.Select((op, i) => (op, i)).Where(t => t.op.Kind == PaintOpKind.DrawString).Select(t => t.i).ToList();

            Assert.True(ruleIndex >= 0, "fraction bar was never drawn");
            Assert.Equal(2, stringIndices.Count);
            Assert.True(ruleIndex < stringIndices[0] && stringIndices[0] < stringIndices[1],
                $"expected rule, then numerator draw, then denominator draw - got rule at {ruleIndex}, strings at [{string.Join(",", stringIndices)}]");
        }

        [Fact]
        public async Task StretchyFence_DrawsGlyphsNotPlainText()
        {
            var html = Wrap("<math><mrow><mo stretchy=\"true\">(</mo><mfrac><mi>x</mi><mi>y</mi></mfrac><mo stretchy=\"true\">)</mo></mrow></math>");

            var (root, container) = await LayoutHarness.LayoutAsync(html, configureRenderContext: RegisterMathFont);
            Assert.NotNull(LayoutHarness.Descendants(root).FirstOrDefault(b => b is CssBoxMath));

            var renderContext = new HtmlRenderContext();
            var recording = new RecordingGraphics(renderContext);
            FragmentPaintHarness.PaintPage(container, recording);

            // A stretched fence paints via the raw-glyph-index primitive (Canvas.DrawGlyphs), not
            // DrawString - see MathLayoutEngine.StretchToken/MathRenderer.
            Assert.Contains(recording.Log, op => op.Kind == PaintOpKind.DrawGlyphs);
        }

        [Fact]
        public async Task Row_TokensDrawLeftToRight_InDocumentOrder()
        {
            var html = Wrap("<math><mi>a</mi><mo>+</mo><mi>b</mi></math>");

            var (root, container) = await LayoutHarness.LayoutAsync(html, configureRenderContext: RegisterMathFont);
            Assert.NotNull(LayoutHarness.Descendants(root).FirstOrDefault(b => b is CssBoxMath));

            var renderContext = new HtmlRenderContext();
            var recording = new RecordingGraphics(renderContext);
            FragmentPaintHarness.PaintPage(container, recording);

            var strings = recording.Log.Where(op => op.Kind == PaintOpKind.DrawString).Select(op => op.Text).ToList();
            // "a"/"b" are single-character mi tokens, so MathML Core's math-auto default italicizes
            // them (see MathItalicMappingsTests); "+" is an mo token, never affected by it.
            Assert.Equal(new[] { char.ConvertFromUtf32(0x1D44E), "+", char.ConvertFromUtf32(0x1D44F) }, strings);
        }
    

        [Fact]
        public async Task ElementBackground_IsFilledAtTheElementsRectangle_BeforeTheTextOverIt()
        {
            var html = Wrap("<math><mi>a</mi><mo style=\"background: rgb(0, 255, 0)\">+</mo><mi>b</mi></math>");

            var (root, container) = await LayoutHarness.LayoutAsync(html, configureRenderContext: RegisterMathFont);
            var math = (CssBoxMath)LayoutHarness.Descendants(root).First(b => b is CssBoxMath);

            var renderContext = new HtmlRenderContext();
            var recording = new RecordingGraphics(renderContext);
            FragmentPaintHarness.PaintPage(container, recording);

            var fills = recording.Log.Select((op, i) => (op, i)).Where(t => t.op.Kind == PaintOpKind.FillRect).ToList();
            var plus = recording.Log.Select((op, i) => (op, i)).Single(t => t.op.Kind == PaintOpKind.DrawString && t.op.Text == "+");

            // The one background is the mo's: drawn before its text, inside the formula, and as wide as the operator it sits behind.
            var fill = Assert.Single(fills);
            Assert.True(fill.i < plus.i, "the background must be drawn before the operator's text");
            Assert.True(fill.op.Bounds.Width > 0 && fill.op.Bounds.Height > 0);
            Assert.True(fill.op.Bounds.X >= math.MathWord.Left - 0.01 && fill.op.Bounds.Right <= math.MathWord.Left + math.MathWord.Width + 0.01);
            Assert.True(math.ElementRectsInPaintOrder().Count(r => r.Element.HtmlTag?.Name == "mo") == 1);
        }

        [Fact]
        public async Task ABoxedToken_IsDrawnOnce()
        {
            var html = Wrap("<math><mtext style=\"color: red\">Hello</mtext></math>");

            var (_, container) = await LayoutHarness.LayoutAsync(html, configureRenderContext: RegisterMathFont);
            var renderContext = new HtmlRenderContext();
            var recording = new RecordingGraphics(renderContext);
            FragmentPaintHarness.PaintPage(container, recording);

            Assert.Single(recording.Log, op => op.Kind == PaintOpKind.DrawString && op.Text == "Hello");
        }
    }
}
