using PeachBrackets.Html.Dom;
using PeachBrackets.Html.Parse;
using PeachBrackets.MathML.Tex;
using System.Linq;
using System.Xml.Linq;
using Xunit;

namespace PeachBrackets.Engine.Tests.MathML
{
    /// <summary>The LaTeX to MathML converter and the pass that finds LaTeX in a document.</summary>
    public class TexToMathMlTests
    {
        // The body of the math element, without the semantics wrapper and the annotation.
        private static string Body(string tex, bool display = false)
        {
            var markup = TexToMathMl.Convert(tex, display);
            var math = XElement.Parse(markup); // it must be well-formed
            var semantics = math.Elements().Single();
            return string.Concat(semantics.Elements().First().ToString(SaveOptions.DisableFormatting));
        }

        [Theory]
        [InlineData("x", "<mi>x</mi>")]
        [InlineData("12.5", "<mn>12.5</mn>")]
        [InlineData("a+b", "<mrow><mi>a</mi><mo>+</mo><mi>b</mi></mrow>")]
        [InlineData("a-b", "<mrow><mi>a</mi><mo>−</mo><mi>b</mi></mrow>")]
        [InlineData("x^2", "<msup><mi>x</mi><mn>2</mn></msup>")]
        [InlineData("x_i", "<msub><mi>x</mi><mi>i</mi></msub>")]
        [InlineData("x_i^2", "<msubsup><mi>x</mi><mi>i</mi><mn>2</mn></msubsup>")]
        [InlineData("x^{n+1}", "<msup><mi>x</mi><mrow><mi>n</mi><mo>+</mo><mn>1</mn></mrow></msup>")]
        [InlineData("\\frac{a}{b}", "<mfrac><mi>a</mi><mi>b</mi></mfrac>")]
        [InlineData("\\sqrt{x}", "<msqrt><mi>x</mi></msqrt>")]
        [InlineData("\\sqrt[3]{x}", "<mroot><mi>x</mi><mn>3</mn></mroot>")]
        [InlineData("\\alpha", "<mi>α</mi>")]
        [InlineData("a\\le b", "<mrow><mi>a</mi><mo>≤</mo><mi>b</mi></mrow>")]
        [InlineData("\\infty", "<mi>∞</mi>")]
        public void TheCoreSubset_BecomesTheMathMlTheStandardNames(string tex, string expected) => Assert.Equal(expected, Body(tex));

        [Fact]
        public void ALargeOperatorWithLimits_TakesThemAboveAndBelow_AnIntegralTakesScripts()
        {
            Assert.Equal("<munderover><mo>∑</mo><mrow><mi>i</mi><mo>=</mo><mn>1</mn></mrow><mi>n</mi></munderover>", Body("\\sum_{i=1}^n"));
            Assert.Equal("<msubsup><mo>∫</mo><mn>0</mn><mn>1</mn></msubsup>", Body("\\int_0^1"));
            Assert.Equal("<mrow><munder><mi>lim</mi><mrow><mi>x</mi><mo>→</mo><mn>0</mn></mrow></munder><mspace width=\"0.1667em\"></mspace></mrow>", Body("\\lim_{x\\to 0}"));
        }

        [Fact]
        public void LeftAndRight_MakeStretchyFences()
        {
            var body = Body("\\left( x \\right]");

            Assert.Contains("stretchy=\"true\"", body);
            Assert.Contains(">(<", body);
            Assert.Contains(">]<", body);
        }

        [Fact]
        public void FontCommands_MapLettersToTheirAlphanumerics()
        {
            Assert.Equal("<mi>𝐱</mi>", Body("\\mathbf{x}"));
            Assert.Equal("<mi>ℝ</mi>", Body("\\mathbb{R}"));
            Assert.Equal("<mi mathvariant=\"normal\">abc</mi>", Body("\\mathrm{abc}"));
        }

        [Fact]
        public void Environments_BecomeTables_WithTheirFences()
        {
            var body = Body("\\begin{pmatrix} a & b \\\\ c & d \\end{pmatrix}");
            var root = XElement.Parse("<r xmlns='x'>" + body + "</r>");

            Assert.Equal(4, root.Descendants().Count(e => e.Name.LocalName == "mtd"));
            Assert.Equal(2, root.Descendants().Count(e => e.Name.LocalName == "mtr"));
            Assert.Contains(">(<", body);
            Assert.Contains(">)<", body);
        }

        [Fact]
        public void Cases_HaveAnOpeningBraceAndLeftAlignedColumns()
        {
            var body = Body("f(x)=\\begin{cases} 1 & x>0 \\\\ 0 & \\text{else} \\end{cases}");

            Assert.Contains("columnalign=\"left left\"", body);
            Assert.Contains("<mtext>else</mtext>", body);
        }

        [Theory]
        [InlineData("\\hat{x}", "<mover accent=\"true\"><mi>x</mi><mo stretchy=\"false\">^</mo></mover>")]
        [InlineData("\\overline{xy}", "<mover accent=\"true\"><mrow><mi>x</mi><mi>y</mi></mrow><mo>¯</mo></mover>")]
        public void Accents_PutTheMarkOverTheBase(string tex, string expected) => Assert.Equal(expected, Body(tex));

        [Fact]
        public void AnUnknownCommandOrEnvironment_IsShownAsAnError_NotDropped()
        {
            Assert.Contains("<merror><mtext>\\unknowncommand</mtext></merror>", Body("a \\unknowncommand b"));
            Assert.Contains("<merror>", Body("\\begin{nonsense}x\\end{nonsense}"));
            Assert.Contains("<merror>", Body("x}"));
        }

        [Fact]
        public void TheSourceIsKeptInAnAnnotation_AndTheDisplayIsSet()
        {
            var markup = TexToMathMl.Convert("a<b", display: true);
            var math = XElement.Parse(markup);

            Assert.Equal("block", math.Attribute("display")!.Value);
            Assert.Equal("application/x-tex", math.Descendants("annotation").Single().Attribute("encoding")!.Value);
            Assert.Equal("a<b", math.Descendants("annotation").Single().Value);
        }

        private static string Names(CssBox box) => string.Join(",", box.Boxes.Select(b => b.HtmlTag?.Name ?? ("#" + b.Text)));

        [Fact]
        public void ADocumentsMathSpansAndDelimiters_BecomeMathElements()
        {
            var root = HtmlParser.ParseDocument("<p>Let <span class=\"math\">\\(x^2\\)</span> and \\(y\\) cost $5 or $z$ then $$w$$ ok.</p><div class=\"math\">\\[a\\]</div><code>\\(no\\)</code>");
            TexMathRewriter.Rewrite(root, forScripts: false);

            var paragraph = Find(root, "p");
            Assert.Equal("#Let ,span,# and ,math,# cost $5 or ,math,# then ,math,# ok.", Names(paragraph));
            Assert.Equal("math", Names(Find(root, "div")));
            Assert.Equal("#\\(no\\)", Names(Find(root, "code")));
        }

        private static CssBox Find(CssBox box, string name) =>
            box.HtmlTag?.Name == name ? box : box.Boxes.Select(child => Find(child, name)).FirstOrDefault(found => found is not null)!;
    }
}
