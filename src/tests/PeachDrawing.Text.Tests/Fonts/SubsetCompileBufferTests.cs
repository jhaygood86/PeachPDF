using PeachDrawing.Text.Export;
using PeachPDF.Tests.TestSupport;

namespace PeachDrawing.Text.Tests.Fonts
{
    /// <summary>Compiling a subset reuses one buffer per thread, so each exported font must be its own copy of the bytes and not depend on what was compiled before it.</summary>
    public class SubsetCompileBufferTests
    {
        private static byte[] Export(Typeface typeface, string text) =>
            TypefaceExporter.ExportSubset(typeface, text.Select(c => typeface.GlyphOf(c)).Distinct(), keepCharacterMap: true).Data.ToArray();

        [Fact]
        public void AnExportedSubsetIsNotChangedByTheSubsetsCompiledAfterIt()
        {
            var typeface = TypefaceFixtures.FromBytes(File.ReadAllBytes(BundledFonts.Ttf));

            var large = Export(typeface, "The quick brown fox jumps over the lazy dog 0123456789 ABCDEFGHIJKLMNOPQRSTUVWXYZ");
            var largeCopy = large.ToArray();
            var small = Export(typeface, "A");
            var smallCopy = small.ToArray();
            var largeAgain = Export(typeface, "The quick brown fox jumps over the lazy dog 0123456789 ABCDEFGHIJKLMNOPQRSTUVWXYZ");

            Assert.True(small.Length < large.Length);
            Assert.Equal(largeCopy, large);
            Assert.Equal(smallCopy, small);
            Assert.Equal(large, largeAgain);
            Assert.Equal(smallCopy, Export(typeface, "A"));
        }
    }
}
