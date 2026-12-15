using PeachDrawing.Text.Shaping;
using PeachDrawing.Text.Internal.Fonts;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using PeachDrawing.Text.Internal.Fonts.OpenType;
using PeachPDF.Tests.TestSupport;
using PeachDrawing.Text.Internal.Text;
using PeachDrawing.Text.Internal.Text.Shaping.Khmer;
using Xunit;

namespace PeachDrawing.Text.Tests.Fonts
{
    /// <summary>
    /// GPOS lookups that filter marks, shaped with a font (<see cref="BundledFonts.MarkFilteringSet"/>)
    /// whose Latin lookups all filter to the grave accent, by a mark filtering set or (after D) a mark
    /// attachment type: the acute is a mark their coverage includes, but not one they may position.
    /// Every expected position is HarfBuzz's own output for this font.
    /// </summary>
    public class GposMarkFilteringSetTests
    {
        private const int GraveGlyph = 4;
        private const int AcuteGlyph = 5;
        private const int ReahmukGlyph = 7;
        private const int MacronGlyph = 9;
        private const int SignUGlyph = 10;

        private static IReadOnlyList<PlacedGlyph> Shape(string text, ShapeSettings settings)
        {
            var face = FontFileData.GetOrCreateFrom(File.ReadAllBytes(BundledFonts.MarkFilteringSet)).Fontface;
            return new OpenTypeDescriptor("mark-filtering-test", "mark-filtering-test", face).Shape(text, settings);
        }

        private static PlacedGlyph ShapeLatinMark(char baseLetter, char mark) =>
            Shape(string.Concat(baseLetter, mark), new ShapeSettings(ScriptTag: "latn"))[1];

        [Theory]
        [InlineData('A')]
        [InlineData('B')]
        [InlineData('D')]
        public void MarkAttachment_PositionsAMarkInTheFilteringSet(char baseLetter)
        {
            var grave = ShapeLatinMark(baseLetter, '̀');

            Assert.Equal(GraveGlyph, grave.GlyphIndex);
            Assert.Equal(700, grave.YOffset);
        }

        [Theory]
        [InlineData('A')]
        [InlineData('B')]
        [InlineData('D')]
        public void MarkAttachment_LeavesAMarkOutsideTheFilteringSetUnpositioned(char baseLetter)
        {
            // A is a base (mark-to-base), B a ligature (mark-to-ligature), D a base whose lookup filters by
            // mark attachment type rather than a set.
            var acute = ShapeLatinMark(baseLetter, '́');

            Assert.Equal(AcuteGlyph, acute.GlyphIndex);
            Assert.Equal(0, acute.YOffset);
            Assert.Null(acute.AttachedToIndex);
        }

        [Theory]
        [InlineData('A')]
        [InlineData('B')]
        [InlineData('D')]
        public void MarkAttachment_PositionsAGlyphGdefDoesNotClassAsAMark(char baseLetter)
        {
            // The macron is in the lookups' mark coverage but is a GDEF base, so mark filtering does not apply to it.
            var macron = ShapeLatinMark(baseLetter, '̄');

            Assert.Equal(MacronGlyph, macron.GlyphIndex);
            Assert.Equal(700, macron.YOffset);
        }

        [Fact]
        public void ChainingContext_StartsOnAMarkInTheFilteringSet()
        {
            Assert.Equal(50, ShapeLatinMark('C', '̀').YOffset);
        }

        [Fact]
        public void ChainingContext_DoesNotStartOnAMarkOutsideTheFilteringSet()
        {
            Assert.Equal(0, ShapeLatinMark('C', '́').YOffset);
        }

        [Fact]
        public void KhmerBelowBaseSign_IsAttachedByBlwm()
        {
            // The sign u sits at 250, 150 below the line, under a ka 600 wide.
            const string text = "\u1780\u17BB";
            var categories = text.Select(c => KhmerCategoryClassifier.Classify(c)).ToList();
            var sign = Shape(text, new ShapeSettings(ScriptTag: "khmr", KhmerCategories: categories))[1];

            Assert.Equal(SignUGlyph, sign.GlyphIndex);
            Assert.Equal(-350, sign.XOffset);
            Assert.Equal(-150, sign.YOffset);
        }

        [Fact]
        public void KhmerMark_KeepsTheAdvanceDistGivesIt()
        {
            // The reahmuk has no advance of its own and takes 300 from `dist`. HarfBuzz applies `dist` to
            // every run and its Khmer shaper zeroes no mark's advance, so the reahmuk stays after the ka.
            const string text = "\u1780\u17C7";
            var categories = text.Select(c => KhmerCategoryClassifier.Classify(c)).ToList();
            var reahmuk = Shape(text, new ShapeSettings(ScriptTag: "khmr", KhmerCategories: categories))[1];

            Assert.Equal(ReahmukGlyph, reahmuk.GlyphIndex);
            Assert.Equal(300, reahmuk.XAdvanceDelta);
            Assert.Equal(0, reahmuk.XOffset);
        }
    }
}
