using PeachBrackets.Html.Dom;
using PeachDrawing.Text.Unicode;
using PeachPDF.Tests.TestSupport;
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace PeachBrackets.Engine.Tests.Html.Core
{
    /// <summary>
    /// The HTML layout path gives Sinhala words their script tag and Universal Shaping Engine categories; the shaping itself is
    /// compared with HarfBuzz's in the text engine's tests.
    /// </summary>
    public class SinhalaUseCharacterizationTests
    {
        [Fact]
        public async Task EndToEndLayout_SinhalaWord_ResolvesScriptTagAndUseCategories()
        {
            string font = Convert.ToBase64String(File.ReadAllBytes(BundledFonts.Sinhala));
            var html = $@"<!DOCTYPE html>
<html><head><style>
@font-face {{ font-family: 'SinhTest'; src: url('data:font/truetype;base64,{font}') format('truetype'); }}
body {{ font-family: 'SinhTest'; font-size: 14pt; }}
</style></head>
<body><p>කෙ</p></body>
</html>";

            var (root, _) = await LayoutHarness.LayoutAsync(html, pageWidth: 595, pageHeight: 842, margin: 0);
            var paragraph = LayoutHarness.Descendants(root).First(b => b.HtmlTag?.Name.Equals("p", StringComparison.OrdinalIgnoreCase) == true);
            var word = LayoutHarness.Descendants(paragraph).Prepend(paragraph)
                .SelectMany(b => b.Words.OfType<CssRectWord>()).First(w => w.Text != "\n");

            Assert.Equal("sinh", word.ScriptTag);
            Assert.Equal([UseCategory.B, UseCategory.VPre], word.EffectiveUseCategories);
        }
    }
}
