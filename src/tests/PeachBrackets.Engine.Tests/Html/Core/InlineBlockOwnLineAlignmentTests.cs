using PeachBrackets.Html;
using PeachBrackets.Html.Dom;
using PeachDrawing.Core;
using PeachDrawing.PDF;
using PeachPDF.Rendering;

namespace PeachBrackets.Engine.Tests.Html.Core
{
    /// <summary>
    /// An inline-block with a width of its own aligns the inline content inside it (<c>text-align</c>, <c>direction</c>) against its own edges, as a block does:
    /// the text of a box with only inline content used to be flowed into the line of its parent and stay at the left whatever the box said.
    /// </summary>
    public class InlineBlockOwnLineAlignmentTests
    {
        private static async Task<CssBox> LayOutAsync(string body)
        {
            var html = $"<!DOCTYPE html><html><body style='margin:0;font:14px Arial'>{body}</body></html>";
            var renderContext = new HtmlRenderContext();
            var container = new HtmlContainerInt(renderContext) { MediaType = MediaType.Screen };
            await container.SetHtml(html, null);
            var size = new Size(900, 842);
            container.PageSize = PeachBrackets.Utilities.Utils.ToPixels(size, 1.0);
            container.MaxSize = PeachBrackets.Utilities.Utils.ToPixels(size, 1.0);
            using var graphics = PdfCanvas.CreateMeasuring(renderContext, size);
            await container.PerformLayout(graphics);
            return container.Root!;
        }

        private static CssRect? Word(CssBox box, string text)
        {
            foreach (var w in box.Words)
            {
                if (w.Text == text) return w;
            }

            foreach (var c in box.Boxes)
            {
                if (Word(c, text) is { } found) return found;
            }

            return null;
        }

        [Theory]
        [InlineData("text-align:right", "right")]
        [InlineData("direction:rtl", "right")]
        [InlineData("text-align:center", "center")]
        [InlineData("", "left")]
        public async Task TheTextOfAnInlineBlock_IsAlignedWithinTheBox(string style, string where)
        {
            var root = await LayOutAsync($"<div style='display:inline-block;width:200px;{style}'>Word</div>");

            var word = Word(root, "Word")!;
            var left = 0.0;
            var right = 200 * 0.75;

            switch (where)
            {
                case "right":
                    Assert.Equal(right, word.Right, 1);
                    break;
                case "center":
                    Assert.Equal((left + right) / 2, (word.Left + word.Right) / 2, 1);
                    break;
                default:
                    Assert.Equal(left, word.Left, 1);
                    break;
            }
        }
    }
}
