using PeachBrackets.Html;
using PeachBrackets.Html.Dom;
using PeachDrawing.Core;
using PeachDrawing.PDF;
using PeachPDF.Rendering;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace PeachBrackets.Engine.Tests.Integration
{
    /// <summary>
    /// CSS Lists 3 §4.4.1 as written: an element's counters are the ones its previous sibling (or, with none, its parent) holds that the element
    /// preceding it in tree order also holds, with that element's values; a reset replaces a counter a previous sibling created and nests in
    /// any other. Chrome behaves differently and web-platform-tests css/css-lists/counters-scope-001..004 expect something else again.
    /// </summary>
    public class CounterScopeIntegrationTests
    {
        [Fact]
        public async Task ASiblingsResetIsSeenByTheElementsAfterIt()
        {
            // counters-scope-001 as css-lists-3 section 4.4.1 specifies it (the reference expects 1 2 1 1 1 1 1 3 3 1 1 1, which Chrome and the spec text both fail).
            var output = await GeneratedText(
                "<style>.scope { counter-reset: c 1; } .scope::before, .scope::after { content: counter(c); } .c::before { content: counter(c); }" +
                ".one::before { counter-reset: c 2; } .two { counter-reset: c 3; }</style>" +
                "<div><span class='scope'><span class='one c'><span class='c'></span></span><span class='c'></span></span><span class='c'></span>" +
                "<span class='scope'><span class='two c'><span class='c'></span></span><span class='c'></span></span><span class='c'></span></div>");

            Assert.Equal("1 2 2 1 1 1 1 3 3 3 3 1", output);
        }

        [Fact]
        public async Task ASiblingResetReplacesAnEarlierSiblingsCounterButNestsInAnAncestors()
        {
            // counters-scope-004 as written in section 4.4.1 (the reference expects 1 1 R 2 3).
            var output = await GeneratedText(
                "<style>.reset { counter-reset: c; } .rb::before { counter-reset: c; content: 'R'; } .use { counter-increment: c; }" +
                ".use::before { content: counters(c, '.') ' '; }</style>" +
                "<div><span class='reset'></span><span class='use'></span><span class='reset'></span><span class='use'></span>" +
                "<span class='rb'><span class='use'></span><span class='reset'></span><span class='use'></span></span></div>");

            Assert.Equal("1 1 R 1.1 1.1", output);
        }

        [Fact]
        public async Task AnInnerElementsCounterIsSeenByItsFollowingSiblings()
        {
            // A counter an element instantiates is in the counters of the siblings after it, so the last item sees the inner one.
            var output = await GeneratedText(
                "<style>.r { counter-reset: c; } .u { counter-increment: c; } .u::before { content: counters(c, '.') ' '; }</style>" +
                "<div class='r'><span class='u'></span><div class='r'><span class='u'></span><span class='u'></span></div><span class='u'></span></div>");

            Assert.Equal("1 1.1 1.2 1.3", output);
        }

        private static async Task<string> GeneratedText(string body)
        {
            var renderContext = new HtmlRenderContext { PixelsPerPoint = 1.0 };
            var container = new HtmlContainerInt(renderContext);
            await container.SetHtml($"<!DOCTYPE html><html><head></head><body>{body}</body></html>", null);

            var size = new Size(595, 842);
            container.PageSize = PeachBrackets.Utilities.Utils.ToPixels(size, 1.0);
            container.MaxSize = PeachBrackets.Utilities.Utils.ToPixels(size, 1.0);

            using var graphics = PdfCanvas.CreateMeasuring(renderContext, size);
            await container.PerformLayout(graphics);

            Assert.NotNull(container.Root);

            List<string> parts = [];
            Collect(container.Root!, parts);
            return string.Join(' ', parts);
        }

        private static void Collect(CssBox box, List<string> parts)
        {
            if (box.IsBeforePseudoElement || box.IsAfterPseudoElement)
            {
                var text = new StringBuilder();
                AppendText(box, text);
                parts.Add(text.ToString().Trim());
                return;
            }

            foreach (var child in box.Boxes) Collect(child, parts);
        }

        private static void AppendText(CssBox box, StringBuilder text)
        {
            if (box.Text is { Length: > 0 } own) text.Append(own);
            foreach (var child in box.Boxes) AppendText(child, text);
        }
    }
}
