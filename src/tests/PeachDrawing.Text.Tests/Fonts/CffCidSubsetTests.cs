using System.Linq;
using PeachPDF.Tests.TestSupport;
using PeachDrawing.Text.Export;
using PeachDrawing.Text.Internal.Fonts.OpenType;
using static PeachDrawing.Text.Tests.Fonts.SyntheticCidCff;

namespace PeachDrawing.Text.Tests.Fonts
{
    /// <summary>What is left of a CFF after subsetting: its glyphs, its font dictionaries and its subroutines.</summary>
    public class CffCidSubsetTests
    {
        private const byte CallSubr = 10;
        private const byte Return = 11;
        private const byte EndChar = 14;
        private const byte RMoveTo = 21;
        private const byte CallGSubr = 29;

        /// <summary>A short line that is different for each number from 0 to 99, so that no two glyphs look alike.</summary>
        private static byte[] Line(int n) => [(byte)(140 + n), 139, RMoveTo, 149, (byte)(140 + n), 5];

        private static byte[] Font(int glyphCount) => Build(
            [.. Enumerable.Range(0, glyphCount).Select(i => (byte[])[.. Line(i % 97), EndChar])], [new FontDict(500)], new byte[glyphCount]);

        private static CidCffReader Subset(byte[] cff, params int[] glyphs)
        {
            var subset = CffSubsetter.Subset(cff, glyphs);
            Assert.NotNull(subset);
            return new CidCffReader(subset!);
        }

        private static int[] CidsInGlyphOrder(CidCffReader subset) =>
            [.. subset.GlyphOfCid.OrderBy(entry => entry.Value).Select(entry => entry.Key)];

        [Fact]
        public void AGlyphsCid_IsItsIdInTheSourceFont_WhateverTheSourcesOwnCharsetSays()
        {
            byte[] cff = Font(700);
            var source = new CffTable(cff, 0);

            var subset = Subset(cff, 517, 3, 258, 3);

            Assert.Equal([0, 3, 258, 517], CidsInGlyphOrder(subset));
            foreach (int glyph in subset.GlyphOfCid.Keys)
                Assert.Equal(CidCffReader.Outline(source, glyph), subset.Outline(glyph));

            // The same operators, each once: every offset in the source is written as long as the subset writes it.
            Assert.Equal(new CidCffReader(cff).TopDictLength, subset.TopDictLength);
        }

        [Fact]
        public void ATableInsideAFontFile_IsSubsetWithoutBeingCopied()
        {
            // Long charstrings, so that the table is far bigger than what its index and the subset take.
            byte[] cff = Build([.. Enumerable.Range(0, 100).Select(i => (byte[])[.. Enumerable.Repeat(Line(i % 97), 1500).SelectMany(line => line), EndChar])],
                [new FontDict(500)], new byte[100]);
            byte[] file = [.. new byte[1234], .. cff, .. new byte[99]];
            int[] glyphs = [3, 42];

            Assert.Equal(CffSubsetter.Subset(cff, glyphs), CffSubsetter.Subset(file.AsMemory(1234, cff.Length), glyphs));

            long allocated = AllocationProbe.Bytes(() => CffSubsetter.Subset(file.AsMemory(1234, cff.Length), glyphs), iterations: 1);
            Assert.True(allocated < cff.Length / 2, $"Subsetting a table of {cff.Length:N0} bytes allocated {allocated:N0}.");
        }

        [Fact]
        public void ExportingASubset_DoesNotCopyTheTypefacesTable()
        {
            // A bundled CFF font with its outlines swapped for a CID-keyed table of far more bytes than the rest of the work takes.
            var tables = SyntheticUvsFont.ReadTables(File.ReadAllBytes(BundledFonts.Otf), out var version);
            int glyphCount = (tables["maxp"][4] << 8) | tables["maxp"][5];
            byte[] line = [.. Enumerable.Repeat(Line(7), 500).SelectMany(bytes => bytes), EndChar];
            tables["CFF "] = Build([.. Enumerable.Repeat(line, glyphCount)], [new FontDict(500)], new byte[glyphCount]);
            var set = new FontSet();
            var family = set.AddData(SyntheticUvsFont.WriteTables(tables, version), new AddOptions { FamilyName = "CidExport-" + Guid.NewGuid().ToString("N") });
            Assert.True(family.TryMatch(new TypefaceQuery(), out var match));

            Assert.Equal(ExportedFontFormat.CompactFontFormat, TypefaceExporter.ExportSubset(match.Typeface, [3, 42], keepCharacterMap: false).Format);
            long allocated = AllocationProbe.Bytes(() => TypefaceExporter.ExportSubset(match.Typeface, [3, 42], keepCharacterMap: false), iterations: 1);

            Assert.True(allocated < tables["CFF "].Length / 2, $"Exporting two glyphs of a {tables["CFF "].Length:N0} byte table allocated {allocated:N0}.");
        }

        [Fact]
        public void SubroutinesNoGlyphNeeds_AreNotCopied()
        {
            byte[] cff = Build([[EndChar], [.. Line(1), EndChar], [.. Line(2), EndChar]], [new FontDict(500, new byte[400_000])], new byte[3], new byte[400_000]);

            long allocated = AllocationProbe.Bytes(() => CffSubsetter.Subset(cff, [1]), iterations: 1);

            Assert.True(allocated < 400_000, $"Subsetting a font with 800,000 bytes of subroutines allocated {allocated:N0}.");
        }

        [Fact]
        public void AnOffsetPastTheTable_IsNotFollowedIntoTheRestOfTheFile()
        {
            byte[] cff = Font(20);
            int cut = cff.Length - 10;
            Assert.Null(CffSubsetter.Subset(cff.AsMemory(0, cut), [19]));
        }

        [Fact]
        public void AFontThatDoesNotSayWhereItsCharsetIs_GetsOneAllTheSame()
        {
            byte[][] glyphs = [.. Enumerable.Range(0, 10).Select(i => (byte[])[.. Line(i), EndChar])];
            byte[] cff = Build(glyphs, [new FontDict(500)], new byte[10], [], namesItsCharset: false);

            var subset = Subset(cff, 2, 9);

            Assert.Equal([0, 2, 9], CidsInGlyphOrder(subset));
            Assert.Equal(glyphs[9], subset.Charstring(9));
        }

        [Fact]
        public void TheWorkOfEveryGlyph_CountsTowardsOneBudget()
        {
            // Each glyph makes 4^5 calls that write nothing: within the budget for any one glyph, beyond it for all of them together.
            byte[] glyph = [FirstSubr, CallGSubr, .. Line(1), EndChar];
            byte[][] globals =
            [
                .. Enumerable.Range(1, 5).Select(next => (byte[])
                    [.. Enumerable.Range(0, 4).SelectMany(_ => new[] { (byte)(FirstSubr + next), CallGSubr }), Return]),
                [Return],
                new byte[5000],
            ];
            byte[] cff = Build([.. Enumerable.Repeat(glyph, 20)], [new FontDict(100)], new byte[20], globals);

            Assert.Equal([.. Line(1), EndChar], Subset(cff, 1).Charstring(1));
            Assert.Equal(glyph, Subset(cff, [.. Enumerable.Range(0, 20)]).Charstring(1));
        }

        [Fact]
        public void NotdefIsAlwaysKept_AndGlyphsTheFontDoesNotHaveAreIgnored()
        {
            byte[] cff = Font(3);

            Assert.Equal([0], CidsInGlyphOrder(Subset(cff)));
            Assert.Equal([0, 2], CidsInGlyphOrder(Subset(cff, -1, 2, 3, int.MaxValue)));
            Assert.Equal([.. Line(0), EndChar], Subset(cff).Charstring(0));
        }

        [Theory]
        [InlineData(new[] { 10, 20, 30 }, 0)]
        [InlineData(new[] { 10, 11, 20, 21 }, 0)] // as long either way
        [InlineData(new[] { 10, 11, 12, 20, 21 }, 2)]
        [InlineData(new[] { 1, 2, 3, 600, 601, 602 }, 2)]
        public void TheCharset_IsWrittenAsRangesWhenThatIsShorter(int[] glyphs, int format)
        {
            var subset = Subset(Font(700), glyphs);

            Assert.Equal(format, subset.CharsetFormat);
            Assert.Equal([0, .. glyphs], CidsInGlyphOrder(subset));
        }

        [Fact]
        public void AWholeFont_IsOneRange()
        {
            var subset = Subset(Font(700), [.. Enumerable.Range(0, 700)]);

            Assert.Equal(2, subset.CharsetFormat);
            Assert.Equal(Enumerable.Range(0, 700), CidsInGlyphOrder(subset));
        }

        [Fact]
        public void AGlyph_KeepsItsFontDictionary_AndTheOnesNoGlyphUsesAreLeftOut()
        {
            byte[] cff = Build(
                [.. Enumerable.Range(0, 6).Select(i => (byte[])[.. Line(i), EndChar])],
                [new FontDict(100), new FontDict(101), new FontDict(102), new FontDict(103)],
                [3, 0, 1, 2, 1, 0]);

            var subset = Subset(cff, 2, 4, 5);

            Assert.Equal(3, subset.FontDictCount);
            Assert.Equal(103, subset.NominalWidth(0));
            Assert.Equal(101, subset.NominalWidth(2));
            Assert.Equal(101, subset.NominalWidth(4));
            Assert.Equal(100, subset.NominalWidth(5));
        }

        [Fact]
        public void AFontDictionaryThatDoesNotExist_FailsOnlyWhenAGlyphNeedsIt()
        {
            byte[] cff = Build([[EndChar], [.. Line(1), EndChar], [EndChar]], [new FontDict(100)], [0, 0, 7]);

            Assert.Null(CffSubsetter.Subset(cff, [2]));
            Assert.Equal([.. Line(1), EndChar], Subset(cff, 1).Charstring(1));
        }

        [Fact]
        public void ASharedGlobalSubroutine_CallsTheLocalSubroutineOfEachGlyphsOwnFontDictionary()
        {
            byte[] glyph = [FirstSubr, CallGSubr, EndChar];
            byte[] cff = Build(
                [[EndChar], [EndChar], [EndChar], glyph, [EndChar], glyph],
                [new FontDict(100, [.. Line(1), Return]), new FontDict(101, [.. Line(2), Return])],
                [0, 0, 0, 0, 0, 1],
                [FirstSubr, CallSubr, Return]);

            var subset = Subset(cff, 3, 5);

            Assert.Equal([.. Line(1), EndChar], subset.Charstring(3));
            Assert.Equal([.. Line(2), EndChar], subset.Charstring(5));
            Assert.Equal(0, subset.Table.GlobalSubrs.Count);
            Assert.Equal(0, subset.Table.LocalSubrsFor(subset.GlyphOfCid[3]).Count);
            Assert.Equal(0, subset.Table.LocalSubrsFor(subset.GlyphOfCid[5]).Count);
            Assert.Equal(100, subset.NominalWidth(3));
            Assert.Equal(101, subset.NominalWidth(5));
            Assert.Equal(6, subset.PrivateDict(5).Length); // the width alone, without the operator that points at subroutines
        }

        [Fact]
        public void WhenAGlyphCannotBeFollowed_EveryCharstringAndSubroutineIsKeptAsItWas()
        {
            byte[][] locals = [[.. Line(1), Return], [.. Line(2), Return], [.. Line(3), Return]];
            byte[] global = [33, CallSubr, Return];
            byte[] plain = [FirstSubr, CallGSubr, EndChar];
            byte[] computed = [FirstSubr, 140, 12, 10, CallSubr, EndChar]; // calls subroutine 0 + 1, a sum the glyph does itself
            byte[] cff = Build([[EndChar], [EndChar], plain, computed], [new FontDict(100), new FontDict(101, locals)], [0, 0, 1, 1], global);

            var subset = Subset(cff, 2, 3);

            Assert.Equal([0, 2, 3], CidsInGlyphOrder(subset));
            Assert.Equal(plain, subset.Charstring(2));
            Assert.Equal(computed, subset.Charstring(3));
            Assert.NotEmpty(subset.Outline(2));
            Assert.Equal(CidCffReader.Outline(new CffTable(cff, 0), 2), subset.Outline(2));

            Assert.Equal(locals, Items(subset.Table.LocalSubrsFor(subset.GlyphOfCid[2])));
            Assert.Equal([global], Items(subset.Table.GlobalSubrs));
            Assert.Equal(0, subset.Table.LocalSubrsFor(0).Count);
            Assert.Equal(100, subset.NominalWidth(0));
            Assert.Equal(101, subset.NominalWidth(2));
            Assert.Equal(12, subset.PrivateDict(2).Length);
        }

        [Fact]
        public void TheGlyphsOwnLength_CountsTowardsTheRoomTheyMayTake()
        {
            byte[] own = [.. Enumerable.Range(2, 20).SelectMany(Line)];
            byte[] cff = Build([[EndChar], [.. own, FirstSubr, CallSubr, EndChar]], [new FontDict(100, [.. Line(1), Return])], [0, 0]);

            var subset = Subset(cff, 1);

            Assert.Equal([.. own, .. Line(1), EndChar], subset.Charstring(1));
            Assert.Equal(0, subset.Table.LocalSubrsFor(1).Count);
        }

        [Fact]
        public void SubroutinesThatWouldTakeMoreRoomWrittenOut_AreKept()
        {
            byte[] shared = [.. Enumerable.Range(0, 50).SelectMany(Line), Return];
            byte[] glyph = [FirstSubr, CallSubr, EndChar];
            byte[] cff = Build([.. Enumerable.Repeat(glyph, 20)], [new FontDict(100, shared)], new byte[20]);

            byte[] all = CffSubsetter.Subset(cff, [.. Enumerable.Range(0, 20)])!;
            var kept = new CidCffReader(all);

            Assert.Equal(glyph, kept.Charstring(7));
            Assert.Equal([shared], Items(kept.Table.LocalSubrsFor(0)));
            Assert.Equal(CidCffReader.Outline(new CffTable(cff, 0), 7), kept.Outline(7));
            Assert.True(all.Length <= cff.Length, $"{all.Length} bytes from {cff.Length}");
        }

        [Fact]
        public void AFontThatIsNotCidKeyed_KeepsEveryGlyphsPlace_WithItsSubroutinesWrittenOut()
        {
            byte[] glyph = [FirstSubr, CallGSubr, EndChar];
            byte[] cff = SyntheticCff.OrdinaryFont([[EndChar], glyph, glyph], [[.. Line(1), Return]]);

            var table = new CffTable(CffSubsetter.Subset(cff, [2])!, 0);

            Assert.True(table.IsSupported);
            Assert.False(table.IsCidKeyed);
            Assert.Equal([[EndChar], [EndChar], [.. Line(1), EndChar]], Items(table.CharStrings));
            Assert.Equal(0, table.GlobalSubrs.Count);
        }

        [Fact]
        public void AFontThatIsNotCidKeyed_LosesItsUnusedOutlines_AlsoWhenItsSubroutinesAreKept()
        {
            byte[] computed = [FirstSubr, 140, 12, 10, CallGSubr, EndChar]; // calls subroutine 0 + 1, a sum the glyph does itself
            byte[][] globals = [[.. Line(1), Return], [.. Line(2), Return]];
            byte[] cff = SyntheticCff.OrdinaryFont([[EndChar], [.. Line(3), EndChar], computed], globals);

            var table = new CffTable(CffSubsetter.Subset(cff, [2])!, 0);

            Assert.Equal([[EndChar], [EndChar], computed], Items(table.CharStrings));
            Assert.Equal(globals, Items(table.GlobalSubrs));
        }

        private static byte[][] Items(CffIndex index)
        {
            var items = new byte[index.Count][];
            for (var i = 0; i < items.Length; i++)
                items[i] = index[i].ToArray();
            return items;
        }
    }
}
