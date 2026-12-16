using PeachPDF.Rendering;
using PeachDrawing.Core;
using PeachBrackets.Svg;
using PeachPDF.Tests.TestSupport;
using System.Linq;
using System.Xml.Linq;
using Xunit;

namespace PeachBrackets.Engine.Tests.Svg
{
    /// <summary>
    /// <c>text-anchor</c> is inherited (SVG 2 §11.10.1): a <c>&lt;tspan&gt;</c> without its own value aligns its chunk by its
    /// <c>&lt;text&gt;</c>'s anchor, and a <c>&lt;text&gt;</c> by an ancestor's. Each case is compared with the same text anchored
    /// on the element itself, so the assertions do not depend on the font's advances.
    /// </summary>
    public class SvgTextAnchorInheritanceTests
    {
        private static readonly HtmlRenderContext RenderContext = new() { PixelsPerPoint = 1.0 };

        private static TestRecordingGraphics Render(string content)
        {
            var markup = $"""<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 400 100">{content}</svg>""";
            var root = XDocument.Parse(markup).Root!;
            var css = SvgCssStyling.BuildStyleData(SvgCssStyling.CollectStyleText(root), RenderContext);
            var document = SvgTreeBuilder.Build(new XElementSvgSourceNode(root, root, css, "print"), RenderContext);
            var g = new TestRecordingGraphics();
            SvgRenderer.RenderInto(g, document, new Rect(0, 0, 400, 100));
            return g;
        }

        /// <summary>The x of every glyph drawn, in paint order.</summary>
        private static double[] Xs(TestRecordingGraphics g) => [.. g.DrawStringCalls.Select(c => c.PaintPoint.X)];

        private static void AssertSameXs(TestRecordingGraphics expected, TestRecordingGraphics actual)
        {
            Assert.NotEmpty(expected.DrawStringCalls);
            Assert.Equal(Xs(expected), Xs(actual), (a, b) => System.Math.Abs(a - b) < 1e-6);
        }

        private const string Middle = """<text y="50" font-size="20"><tspan x="200" text-anchor="middle">Middle anchored</tspan></text>""";

        [Theory]
        [InlineData("""<text text-anchor="middle" y="50" font-size="20"><tspan x="200">Middle anchored</tspan></text>""")]
        [InlineData("""<text text-anchor="middle" x="200" y="50" font-size="20"><tspan>Middle anchored</tspan></text>""")]
        [InlineData("""<text style="text-anchor: middle" y="50" font-size="20"><tspan x="200">Middle anchored</tspan></text>""")]
        [InlineData("""<g text-anchor="middle"><text y="50" font-size="20"><tspan x="200">Middle anchored</tspan></text></g>""")]
        [InlineData("""<g text-anchor="middle"><text x="200" y="50" font-size="20">Middle anchored</text></g>""")]
        public void ATspanOrTextWithoutItsOwnAnchor_TakesTheInheritedOne(string content)
        {
            AssertSameXs(Render(Middle), Render(content));
        }

        [Fact]
        public void TheInheritedAnchor_MovesTheTextLeftOfItsStart()
        {
            var start = Render("""<text y="50" font-size="20"><tspan x="200">Middle anchored</tspan></text>""");
            var inherited = Render("""<text text-anchor="middle" y="50" font-size="20"><tspan x="200">Middle anchored</tspan></text>""");

            // A no-op would leave the text starting at x=200, as start-anchored text does.
            Assert.Equal(200, start.DrawStringCalls[0].PaintPoint.X, 3);
            Assert.True(inherited.DrawStringCalls[0].PaintPoint.X < 200);
        }

        [Fact]
        public void EveryLineOfAMultiLineText_TakesTheEndAnchor()
        {
            var inherited = Render("""
                <text text-anchor="end" y="30" font-size="20"><tspan x="200">End anchored</tspan><tspan x="200" dy="24">2nd</tspan></text>
                """);
            var own = Render("""
                <text y="30" font-size="20"><tspan x="200" text-anchor="end">End anchored</tspan><tspan x="200" dy="24" text-anchor="end">2nd</tspan></text>
                """);

            AssertSameXs(own, inherited);
        }

        [Fact]
        public void ATspansOwnAnchor_OverridesTheInheritedOne()
        {
            var overridden = Render("""<text text-anchor="middle" y="50" font-size="20"><tspan x="200" text-anchor="start">Start anchored</tspan></text>""");
            var start = Render("""<text y="50" font-size="20"><tspan x="200">Start anchored</tspan></text>""");

            AssertSameXs(start, overridden);
        }

        [Fact]
        public void InitialOnATspan_ResetsToStart()
        {
            var reset = Render("""<text text-anchor="middle" y="50" font-size="20"><tspan x="200" text-anchor="initial">Start anchored</tspan></text>""");
            var start = Render("""<text y="50" font-size="20"><tspan x="200">Start anchored</tspan></text>""");

            AssertSameXs(start, reset);
        }

        [Theory]
        [InlineData("""<style>.k { text-anchor: initial }</style><g text-anchor="middle"><text class="k" x="200" y="50" font-size="20">Start anchored</text></g>""")]
        [InlineData("""<style>.k { text-anchor: initial }</style><text text-anchor="middle" y="50" font-size="20"><tspan class="k" x="200">Start anchored</tspan></text>""")]
        [InlineData("""<style>.k { text-anchor: INITIAL }</style><g text-anchor="end"><text class="k" x="200" y="50" font-size="20">Start anchored</text></g>""")]
        public void InitialFromAStylesheet_ResetsToStart(string content)
        {
            var start = Render("""<text y="50" font-size="20"><tspan x="200">Start anchored</tspan></text>""");

            AssertSameXs(start, Render(content));
        }

        [Theory]
        [InlineData("unset")]
        [InlineData("inherit")]
        [InlineData("revert")]
        public void AnInheritingKeywordFromAStylesheet_KeepsTheInheritedAnchor(string keyword)
        {
            var inherited = Render($$"""<style>.k { text-anchor: {{keyword}} }</style><g text-anchor="middle"><text class="k" x="200" y="50" font-size="20">Middle anchored</text></g>""");

            AssertSameXs(Render(Middle), inherited);
        }
    }
}
