using PeachDrawing.Core;
using PeachDrawing.PDF;
using PeachDrawing.Text;
using PeachDrawing.Text.Shaping;
using PeachPDF.Tests.TestSupport;
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace PeachPDF.Tests.PdfEngineTests
{
    /// <summary>
    /// A word of an Indic or Khmer script is drawn in another order than it is written, so it carries its own text as
    /// <c>/ActualText</c>; other words do not.
    /// </summary>
    public class ComplexScriptActualTextTests
    {
        private static async Task<string> Draw(string font, string text, string? scriptTag)
        {
            var context = new PdfRenderContext();
            var name = "ActualText-" + Guid.NewGuid().ToString("N");
            await using (var fontStream = File.OpenRead(font))
            {
                await context.AddFont(fontStream, name);
            }

            using var composer = new PdfComposer(context, new PdfComposerOptions { CompressContentStreams = false });
            var canvas = composer.AddPage(200, 200).Canvas;
            canvas.DrawString(text, context.GetFont(name, 20, PaintFontStyle.Regular)!, PaintColor.FromArgb(255, 0, 0, 0),
                new PaintPoint(10, 40), new Size(180, 30), features: ShapeSettings.Default with { ScriptTag = scriptTag });

            using var stream = new MemoryStream();
            composer.Save(stream);
            return Encoding.Latin1.GetString(stream.ToArray());
        }

        [Theory]
        [InlineData("\u0915\u093F", "deva", false)]
        [InlineData("\u1780\u17C1", "khmr", true)]
        public async Task IndicOrKhmerWord_CarriesItsOwnText(string text, string scriptTag, bool khmer)
        {
            string pdf = await Draw(khmer ? BundledFonts.Khmer : BundledFonts.Devanagari, text, scriptTag);

            Assert.Contains("/ActualText <FEFF" + string.Concat(text.Select(c => ((int)c).ToString("X4"))) + ">", pdf);
        }

        [Fact]
        public async Task LatinWord_CarriesNone()
        {
            string pdf = await Draw(BundledFonts.Devanagari, "AV", null);

            Assert.DoesNotContain("/ActualText", pdf);
        }
    }
}
