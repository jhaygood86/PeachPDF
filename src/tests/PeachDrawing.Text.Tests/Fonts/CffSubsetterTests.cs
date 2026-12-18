using System;
using System.IO;
using System.IO.Compression;
using System.Linq;

using PeachDrawing.Text.Internal.Fonts.OpenType;

using Xunit;

namespace PeachDrawing.Text.Tests.Fonts
{
    /// <summary>
    /// Exercised against a real CJK font, because the point of subsetting a CFF is the font that is too
    /// big to embed whole, and because a font that simple to synthesise would not have the shapes that
    /// make this hard: thousands of glyphs, several font dictionaries, and local subroutines that sit
    /// nowhere near the private dictionary naming them.
    /// </summary>
    public class CffSubsetterTests
    {
        private static byte[] LoadCff()
        {
            var path = Path.Combine(AppContext.BaseDirectory, "NotoSansCJK-Subset-CFF.cff.gz");
            using var file = File.OpenRead(path);
            using var compressed = new GZipStream(file, CompressionMode.Decompress);
            using var expanded = new MemoryStream();
            compressed.CopyTo(expanded);
            return expanded.ToArray();
        }

        private static int[] NonEmptyGlyphs(CffIndex charStrings)
        {
            // The checked-in CFF is itself the small output of the original real-font
            // subset. Its unused glyphs are one-byte endchar programs; retain the glyphs
            // that still have outlines so repeated subsetting exercises real charstrings.
            return [.. Enumerable.Range(0, charStrings.Count).Where(glyph => charStrings[glyph].Length > 1)];
        }

        [Fact]
        public void Subset_KeepsTheGlyphsAskedFor_UnderTheirOwnIds()
        {
            var cff = LoadCff();
            var original = new CffTable(cff, 0);
            Assert.True(original.IsSupported);
            Assert.True(original.IsCidKeyed);
            int[] wanted = NonEmptyGlyphs(original.CharStrings);

            var subset = CffSubsetter.Subset(cff, wanted);

            Assert.NotNull(subset);

            // The PDF refers to glyphs by the ids the layout was built with, and a viewer looks them up as CIDs.
            var rewritten = new CidCffReader(subset!);
            Assert.Equal(wanted.Prepend(0).Distinct().Order(), rewritten.GlyphOfCid.Keys.Order());

            foreach (var gid in wanted)
                Assert.Equal(CidCffReader.Outline(original, gid), rewritten.Outline(gid));

            Assert.NotEmpty(rewritten.Outline(wanted[^1]));
        }

        [Fact]
        public void Subset_LeavesOutTheGlyphsNotAskedFor()
        {
            var cff = LoadCff();
            var original = new CffTable(cff, 0);
            var keep = NonEmptyGlyphs(original.CharStrings).Where(glyph => glyph != 0).Take(2).ToArray();

            var rewritten = new CidCffReader(CffSubsetter.Subset(cff, keep)!);

            Assert.Equal(3, rewritten.Table.CharStrings.Count); // .notdef and the two
            Assert.Equal([0, .. keep], rewritten.GlyphOfCid.Keys.Order());
        }

        [Fact]
        public void Subset_TakesNoRoomForTheGlyphsAndSubroutinesLeftOut()
        {
            var cff = LoadCff();
            var original = new CffTable(cff, 0);
            var subset = CffSubsetter.Subset(cff, [.. NonEmptyGlyphs(original.CharStrings).Take(1)]);

            Assert.NotNull(subset);

            // The source font has 65,535 glyphs and thousands of subroutines, so one byte kept for each would be many times this.
            Assert.True(subset!.Length < 2_000, $"The subset of one glyph is {subset.Length:N0} bytes.");
        }

        [Fact]
        public void Subset_NotAFont_ReturnsNull()
        {
            Assert.Null(CffSubsetter.Subset(new byte[] { 1, 2, 3 }, [0]));
        }
    }
}
