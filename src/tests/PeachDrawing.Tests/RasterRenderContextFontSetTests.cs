using PeachDrawing;
using PeachDrawing.Core;
using PeachDrawing.Text;
using PeachPDF.Tests.TestSupport;

namespace PeachDrawing.Tests
{
    /// <summary>A <see cref="RasterRenderContext"/> made over a <see cref="FontSet"/> draws with the fonts that set holds, and with no others when it leaves out the installed ones.</summary>
    public class RasterRenderContextFontSetTests
    {
        [Fact]
        public void ADisallowingSetKeepsTheContextToTheFontsAddedToIt()
        {
            var fonts = new FontSet(includeInstalledFonts: false);
            var name = "FontSetContext-" + Guid.NewGuid().ToString("N");
            fonts.AddData(File.ReadAllBytes(BundledFonts.Ttf), new AddOptions { FamilyName = name });

            var context = new RasterRenderContext(fonts);

            // A font added to the set before the context was made is there without being added to the context again.
            Assert.NotNull(context.GetFont(name, 16, PaintFontStyle.Regular));
            Assert.Null(context.GetFont("Not A Font Anyone Has", 16, PaintFontStyle.Regular));
        }

        [Fact]
        public async Task AFontAddedToTheContextLaterIsAddedToTheSet()
        {
            var fonts = new FontSet(includeInstalledFonts: false);
            var context = new RasterRenderContext(fonts);
            var name = "FontSetLater-" + Guid.NewGuid().ToString("N");
            await using (var stream = File.OpenRead(BundledFonts.Ttf))
                await context.AddFont(stream, name);

            Assert.Contains(name, fonts.AddedFamilyNames);
            Assert.NotNull(context.GetFont(name, 16, PaintFontStyle.Regular));
        }

        [Fact]
        public void ANullSetIsRefused() => Assert.Throws<ArgumentNullException>(() => new RasterRenderContext((FontSet)null!));
    }
}
