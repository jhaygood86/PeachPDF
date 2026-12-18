using PeachDrawing.Text.Export;
using PeachDrawing.Text.Internal.Fonts;
using PeachDrawing.Text.Internal.Fonts.OpenType;
using PeachPDF.Tests.TestSupport;
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace PeachDrawing.Text.Tests.Fonts
{
    /// <summary>
    /// OpenType font collections (<c>.ttc</c>/<c>.otc</c>): reading each face's description, extracting one
    /// face as a standalone font, and discovering every face of a collection as a system font. Uses
    /// collections built from two genuinely different bundled fonts (Source Sans 3, a glyf TTF, and Source
    /// Code Pro, a CFF OTF), so nothing depends on which fonts the host ships.
    /// </summary>
    public class SfntCollectionTests : IDisposable
    {
        private readonly byte[] _sans = File.ReadAllBytes(BundledFonts.Ttf);
        private readonly byte[] _code = File.ReadAllBytes(BundledFonts.Otf);
        private readonly string _directory = Path.Combine(Path.GetTempPath(), "peachpdf-ttc-" + Path.GetRandomFileName());

        public SfntCollectionTests() => Directory.CreateDirectory(_directory);

        public void Dispose() => Directory.Delete(_directory, recursive: true);

        private string Write(string name, byte[] bytes)
        {
            var path = Path.Combine(_directory, name);
            File.WriteAllBytes(path, bytes);
            return path;
        }

        private byte[] Collection() => SyntheticFontCollection.Build(_sans, _code);

        private static string FaceName(byte[] standaloneFont) => TtfFontDescription.LoadDescription(new MemoryStream(standaloneFont)).FontNameInvariantCulture;

        // ---- reading the collection ----------------------------------------------------------------

        [Fact]
        public void IsCollection_RecognisesTheTtcfTagOnly()
        {
            Assert.True(SfntCollection.IsCollection(Collection()));
            Assert.False(SfntCollection.IsCollection(_sans));
            Assert.False(SfntCollection.IsCollection(_code));
            Assert.False(SfntCollection.IsCollection([0x74, 0x74, 0x63]));
        }

        [Fact]
        public void FaceCount_IsTheCollectionsCount_AndOneForAnOrdinaryFont()
        {
            Assert.Equal(2, SfntCollection.FaceCount(new MemoryStream(Collection())));
            Assert.Equal(1, SfntCollection.FaceCount(new MemoryStream(_sans)));
        }

        [Fact]
        public void FaceOffset_OfAnOrdinaryFont_IsZeroForFaceZeroOnly()
        {
            Assert.Equal(0, SfntCollection.FaceOffset(new MemoryStream(_sans), 0));
            Assert.Throws<ArgumentOutOfRangeException>(() => SfntCollection.FaceOffset(new MemoryStream(_sans), 1));
        }

        [Theory]
        [InlineData(-1)]
        [InlineData(2)]
        public void FaceOffset_OutsideTheCollection_Throws(int faceIndex)
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => SfntCollection.FaceOffset(new MemoryStream(Collection()), faceIndex));
        }

        [Fact]
        public void ACollectionClaimingAbsurdlyManyFaces_IsRejectedBeforeAllocatingForThem()
        {
            var bytes = Collection();
            bytes[8] = 0x7F; bytes[9] = 0xFF; bytes[10] = 0xFF; bytes[11] = 0xFF;

            Assert.Throws<InvalidDataException>(() => SfntCollection.FaceCount(new MemoryStream(bytes)));
        }

        // ---- descriptions --------------------------------------------------------------------------

        [Fact]
        public void LoadDescription_ReadsEachFaceOfACollectionByIndex()
        {
            var sansName = TtfFontDescription.LoadDescription(new MemoryStream(_sans)).FontNameInvariantCulture;
            var codeName = TtfFontDescription.LoadDescription(new MemoryStream(_code)).FontNameInvariantCulture;
            Assert.NotEqual(sansName, codeName);

            using var stream = new MemoryStream(Collection());

            Assert.Equal(sansName, TtfFontDescription.LoadDescription(stream, 0).FontNameInvariantCulture);
            Assert.Equal(codeName, TtfFontDescription.LoadDescription(stream, 1).FontNameInvariantCulture);
            // The one-argument overload is face 0 - what a collection means where a single font is expected.
            Assert.Equal(sansName, TtfFontDescription.LoadDescription(stream).FontNameInvariantCulture);
        }

        [Fact]
        public void LoadDescriptions_OfACollectionFile_ListsEveryFaceWithItsIndex()
        {
            var path = Write("pair.ttc", Collection());

            var faces = TtfFontDescription.LoadDescriptions(path);

            Assert.Equal([0, 1], faces.Select(f => f.FaceIndex));
            Assert.Equal(
                [FaceName(_sans), FaceName(_code)],
                faces.Select(f => f.Description.FontNameInvariantCulture));
        }

        [Fact]
        public void LoadDescriptions_OfAnOrdinaryFile_IsThatOneFaceAtIndexZero()
        {
            var faces = TtfFontDescription.LoadDescriptions(Write("plain.ttf", _sans));

            var (index, description) = Assert.Single(faces);
            Assert.Equal(0, index);
            Assert.Equal(FaceName(_sans), description.FontNameInvariantCulture);
        }

        [Fact]
        public void LoadDescriptions_SkipsAFaceThatCannotBeRead_AndKeepsTheRest()
        {
            var bytes = Collection();
            // Point face 1's directory at a table count of zero: an unreadable face, in a readable collection.
            var faceOne = (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(16));
            bytes[faceOne + 4] = 0; bytes[faceOne + 5] = 0;

            var faces = TtfFontDescription.LoadDescriptions(Write("damaged.ttc", bytes));

            Assert.Equal(0, Assert.Single(faces).FaceIndex);
        }

        // ---- extracting a face ---------------------------------------------------------------------

        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        public void ExtractFace_YieldsAStandaloneFontTheTableReadersLoad(int faceIndex)
        {
            var original = faceIndex == 0 ? _sans : _code;

            var face = SfntCollection.ExtractFace(Collection(), faceIndex);

            Assert.False(SfntCollection.IsCollection(face));
            Assert.Equal(FaceName(original), FaceName(face));

            // The rebuilt font is read by the real OpenType table parser and maps characters to the same
            // glyphs as the font it came from.
            OpenTypeDescriptor Descriptor(byte[] bytes) => new("t", "t", FontFileData.GetOrCreateFrom(bytes).Fontface);

            var extracted = Descriptor(face);
            var source = Descriptor(original);
            foreach (var c in "Aagz09")
            {
                Assert.NotEqual(0, extracted.CharCodeToGlyphIndex(new Rune(c)));
                Assert.Equal(source.CharCodeToGlyphIndex(new Rune(c)), extracted.CharCodeToGlyphIndex(new Rune(c)));
            }
        }

        [Fact]
        public void ExtractFace_CopiesEveryTableByteForByte()
        {
            var face = SfntCollection.ExtractFace(Collection(), 0);

            var original = SyntheticUvsFont.ReadTables(_sans, out _);
            var extracted = SyntheticUvsFont.ReadTables(face, out _);

            Assert.Equal(original.Keys, extracted.Keys);
            foreach (var tag in original.Keys)
                Assert.Equal(original[tag], extracted[tag]);
        }

        [Fact]
        public void ExtractFace_AtATableLyingOutsideTheFile_Throws()
        {
            var bytes = Collection();
            // Face 0's first table record: push its length past the end of the file.
            var faceZero = (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(12));
            bytes[faceZero + 12 + 12] = 0x7F;

            Assert.Throws<InvalidDataException>(() => SfntCollection.ExtractFace(bytes, 0));
        }

        [Fact]
        public void ExtractFace_WithNoTables_Throws()
        {
            var bytes = Collection();
            var faceZero = (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(12));
            bytes[faceZero + 4] = 0; bytes[faceZero + 5] = 0;

            Assert.Throws<InvalidDataException>(() => SfntCollection.ExtractFace(bytes, 0));
        }

        // ---- reading a face where it is ------------------------------------------------------------

        [Fact]
        public void FacesOfASharedCollection_AreReadFromOneCopyOfIt_EachAsItself()
        {
            // The Latin face in two versions, as a CJK collection holds its locales, and another font small enough to come with it.
            // A font the process has already read keeps the bytes it was read from, so no other test may use these three.
            byte[] sans = OtherVersion(_sans, 11), variant = OtherVersion(_sans, 12), codePro = OtherVersion(_code, 13);
            var path = Write("shared.ttc", SyntheticFontCollection.Build(sans, variant, codePro));

            Assert.True(FontResolver.TryGetSharedFontSource(path, 0, out var first));
            Assert.True(FontResolver.TryGetSharedFontSource(path, 1, out var second));
            Assert.True(FontResolver.TryGetSharedFontSource(path, 2, out var code));

            Assert.Same(first.Bytes, second.Bytes);
            Assert.Same(first.Bytes, code.Bytes);

            Assert.NotEqual(first.Key, second.Key);
            Assert.NotSame(first, second);
            Assert.NotSame(first.Fontface, second.Fontface);
            Assert.True(FontResolver.TryGetSharedFontSource(path, 1, out var again));
            Assert.Same(second, again);

            Assert.Equal(FaceName(_sans), first.Fontface.FullFaceName);
            Assert.Equal(FaceName(_code), code.Fontface.FullFaceName);

            OpenTypeDescriptor Descriptor(FontFileData source) => new("t", "t", source.Fontface);
            foreach (var (shared, original) in new[] { (first, sans), (second, variant), (code, codePro) })
            {
                var expected = Descriptor(FontFileData.GetOrCreateFrom(original));
                foreach (var c in "Aagz09")
                {
                    var glyph = expected.CharCodeToGlyphIndex(new Rune(c));
                    Assert.Equal(glyph, Descriptor(shared).CharCodeToGlyphIndex(new Rune(c)));
                    Assert.Equal(expected.GlyphIndexToWidth(glyph), Descriptor(shared).GlyphIndexToWidth(glyph));
                }
            }
        }

        /// <summary>The same font but for the revision its head table declares.</summary>
        private static byte[] OtherVersion(byte[] font, byte revision)
        {
            var tables = SyntheticUvsFont.ReadTables(font, out var version);
            tables["head"] = [.. tables["head"]];
            tables["head"][7] = revision;
            return SyntheticUvsFont.WriteTables(tables, version);
        }

        [Fact]
        public void AFaceReadFromItsCollection_IsTheSameFontAsItsStandaloneForm()
        {
            // What src: local() adds is the standalone form, and a document may use both: they have to be one font in it.
            var collection = SyntheticFontCollection.Build(OtherVersion(_sans, 14), _code);
            Assert.True(FontResolver.TryGetSharedFontSource(Write("identity.ttc", collection), 0, out var shared));

            var standalone = SfntCollection.ExtractFace(collection, 0);
            Assert.Same(shared, FontFileData.GetOrCreateFrom(standalone));

            // As when two threads load the two forms at the same time, and the second finds the first when it comes to cache its own.
            Assert.Same(shared, FontFactory.CacheFontSource(FontFileData.CreateCompiledFont(standalone)));
        }

        [Fact]
        public void TheHashOfAFace_IsThatOfItsStandaloneForm_WithAndWithoutThePlatformsSha256()
        {
            // A table of each length modulo four, so that every amount of padding is hashed.
            var tables = SyntheticUvsFont.ReadTables(_sans, out var version);
            for (var i = 0; i < 4; i++)
                tables[$"pad{i}"] = [.. Enumerable.Repeat((byte)0xFF, 8 + i)];
            var collection = SyntheticFontCollection.Build(_code, SyntheticUvsFont.WriteTables(tables, version));

            var expected = FontContentHash.Compute(SfntCollection.ExtractFace(collection, 1));

            Assert.Equal(expected, SfntCollection.HashFace(collection, 1));
            Assert.Equal(expected, SfntCollection.HashFace(collection, 1, () => throw new PlatformNotSupportedException()));
        }

        [Fact]
        public void EveryFaceOfASharedCollection_HasItsTablesChecked()
        {
            var bytes = SyntheticFontCollection.Build(_sans, OtherVersion(_sans, 15));
            var faceOne = (int)BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(16));
            bytes[faceOne + 12 + 12] = 0x7F; // its first table runs past the end of the file
            var path = Write("second-face-damaged.ttc", bytes);

            Assert.True(FontResolver.TryGetSharedFontSource(path, 0, out _));
            Assert.Throws<InvalidDataException>(() => FontResolver.TryGetSharedFontSource(path, 1, out _));
        }

        [Fact]
        public void AFaceWhoseLastTableHasNoPadding_IsSubset()
        {
            // prep is copied into a subset with its padding, and here the file ends where the table does.
            var tables = SyntheticUvsFont.ReadTables(_sans, out var version);
            tables["prep"] = [0xB0, 0x01, 0x21, 0xB0, 0x01];
            var bytes = SyntheticFontCollection.Build(SyntheticUvsFont.WriteTables(tables, version), _sans);
            var faceZero = (int)BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(12));
            for (var record = faceZero + 12; ; record += 16)
            {
                if (Encoding.ASCII.GetString(bytes, record, 4) != "prep")
                    continue;

                BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(record + 8), (uint)bytes.Length);
                break;
            }

            var path = Write("unpadded.ttc", [.. bytes, .. tables["prep"]]);
            Assert.True(FontResolver.TryGetSharedFontSource(path, 0, out var source));
            var typeface = new Typeface(new LoadedTypeface("collection-unpadded", source));

            Assert.True(TypefaceExporter.ExportSubset(typeface, [1, 2], keepCharacterMap: false).IsSubset);
        }

        [Fact]
        public void AFaceReadFromItsCollection_IsStillExportedAsAFontOfItsOwn()
        {
            // Source Code Pro is a name-keyed CFF font, which is embedded whole rather than subset.
            // The revision keeps it from being a font another test has loaded on its own.
            var collection = SyntheticFontCollection.Build(_sans, OtherVersion(_code, 16));
            var source = FontFileData.GetOrCreateFromCollection(collection, 1);
            var typeface = new Typeface(new LoadedTypeface("collection-export", source));

            var exported = TypefaceExporter.ExportSubset(typeface, [1, 2], keepCharacterMap: false).Data.ToArray();

            Assert.Equal(SfntCollection.ExtractFace(collection, 1), exported);
        }

        [Fact]
        public void ACollectionIsNotShared_WhenAFaceIsASmallPartOfIt()
        {
            var bytes = SyntheticFontCollection.Build(_code, _sans);

            Assert.False(SfntCollection.FacesShareMostOf(new MemoryStream(bytes), 0));
            Assert.True(SfntCollection.FacesShareMostOf(new MemoryStream(bytes), 1));
            Assert.False(FontResolver.TryGetSharedFontSource(Write("unshared.ttc", bytes), 0, out _));
        }

        [Fact]
        public void AnOrdinaryFontAndACollectionOfOne_HaveNothingToShare()
        {
            Assert.False(FontResolver.TryGetSharedFontSource(Write("alone.ttf", _sans), 0, out _));
            Assert.False(FontResolver.TryGetSharedFontSource(Write("one.ttc", SyntheticFontCollection.Build(_sans)), 0, out _));
        }

        // ---- registering and discovering -----------------------------------------------------------

        [Fact]
        public void AddFont_WithACollection_RegistersItsFirstFaceAsAStandaloneFont()
        {
            var resolver = new FontResolver { NullIfFontNotFound = true };
            resolver.AddFont(new MemoryStream(Collection()), "FromCollection");

            var face = resolver.ResolveTypeface("FromCollection", 400, false);

            Assert.Equal(FaceName(_sans), face.FaceName);
            var stored = resolver.GetFont(face.FaceName);
            Assert.False(SfntCollection.IsCollection(stored));
            Assert.Equal(FaceName(_sans), FaceName(stored));
        }

        [Fact]
        public void AddFont_WithACollection_AndTheFamilyNameOfALaterFace_RegistersThatFace()
        {
            // A CSS family naming one face of a collection (an @font-face whose src is a .ttc, say) is drawn in that
            // face, not in whichever face happens to come first in the file.
            var codeFamily = TtfFontDescription.LoadDescription(new MemoryStream(_code)).FontFamilyInvariantCulture;
            var resolver = new FontResolver { NullIfFontNotFound = true };
            resolver.AddFont(new MemoryStream(Collection()), codeFamily.ToUpperInvariant());

            var face = resolver.ResolveTypeface(codeFamily, 400, false);

            Assert.Equal(FaceName(_code), face.FaceName);
            Assert.Equal(FaceName(_code), FaceName(resolver.GetFont(face.FaceName)));
        }

        [Fact]
        public void AddFont_WithACollection_AndTheFullNameOfALaterFace_RegistersThatFace()
        {
            // Noto Sans Hebrew's full name is "Noto Sans Hebrew Regular", not its family name.
            var hebrew = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "NotoSansHebrewSubset.ttf"));
            var resolver = new FontResolver { NullIfFontNotFound = true };
            resolver.AddFont(new MemoryStream(SyntheticFontCollection.Build(_sans, hebrew)), FaceName(hebrew));

            Assert.Equal(FaceName(hebrew), resolver.ResolveTypeface(FaceName(hebrew), 400, false).FaceName);
        }

        [Fact]
        public void CollectionFaceNamed_MatchesFamilyOrFullName_IgnoringCase_AndPrefersTheEarliestFace()
        {
            // Noto Sans Hebrew's full name ("... Regular") differs from its family name, so each is matched on its own.
            var hebrewBytes = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "NotoSansHebrewSubset.ttf"));
            var hebrew = TtfFontDescription.LoadDescription(new MemoryStream(hebrewBytes));
            Assert.NotEqual(hebrew.FontFamilyInvariantCulture, hebrew.FontNameInvariantCulture, StringComparer.OrdinalIgnoreCase);
            var collection = SyntheticFontCollection.Build(_code, hebrewBytes);

            Assert.Equal(1, FontResolver.CollectionFaceNamed(collection, hebrew.FontFamilyInvariantCulture.ToUpperInvariant()));
            Assert.Equal(1, FontResolver.CollectionFaceNamed(collection, hebrew.FontNameInvariantCulture.ToLowerInvariant()));

            // Two faces with the same name: the first one, which is also what an unmatched name gets.
            Assert.Equal(1, FontResolver.CollectionFaceNamed(SyntheticFontCollection.Build(_code, _sans, _sans), FaceName(_sans)));
            Assert.Equal(0, FontResolver.CollectionFaceNamed(SyntheticFontCollection.Build(_sans, _code, _sans), FaceName(_sans)));
            Assert.Equal(0, FontResolver.CollectionFaceNamed(Collection(), "No Such Family"));
        }

        [Theory]
        [InlineData("MyFont", "bitmap")]
        [InlineData("Source Sans 3", "bitmap")]
        [InlineData("MyFont", "no name table")]
        [InlineData("Source Sans 3", "no name table")]
        [InlineData("MyFont", "name table past the end")]
        [InlineData("Source Sans 3", "name table past the end")]
        [InlineData("MyFont", "name table offset out of range")]
        [InlineData("Source Sans 3", "name table offset out of range")]
        public void AddFont_WithACollection_WhoseSecondFaceCannotBeRead_RegistersTheFirstFace(string family, string damage)
        {
            // Looking for the face named by the family reads every face's names; one face that cannot be read (a bitmap-only
            // face, one with no name table, or one whose name table starts out of range or runs past the end of the file) is
            // skipped, as ParseSystemFonts skips it, rather than failing the whole collection.
            var collection = SyntheticFontCollection.Build(_code, _sans);
            var entry = TableEntry(collection, faceIndex: 1, damage == "bitmap" ? "head" : "name");
            if (damage == "bitmap")
                Encoding.ASCII.GetBytes("bhed").CopyTo(collection, entry);
            else if (damage == "no name table")
                Encoding.ASCII.GetBytes("namx").CopyTo(collection, entry);
            else if (damage == "name table offset out of range")
                BinaryPrimitives.WriteUInt32BigEndian(collection.AsSpan(entry + 8), 0xFFFFFFF0u);
            else
                BinaryPrimitives.WriteUInt32BigEndian(collection.AsSpan(entry + 8), (uint)collection.Length - 4);
            Assert.ThrowsAny<Exception>(() => TtfFontDescription.LoadDescription(new MemoryStream(collection), 1));
            var resolver = new FontResolver { NullIfFontNotFound = true };
            resolver.AddFont(new MemoryStream(collection), family);

            var face = resolver.ResolveTypeface(family, 400, false);

            Assert.Equal(FaceName(_code), face.FaceName);
            Assert.Equal(FaceName(_code), FaceName(resolver.GetFont(face.FaceName)));
        }

        // The offset of table <paramref name="tag"/>'s entry in the table directory of one face of a collection.
        private static int TableEntry(byte[] collection, int faceIndex, string tag)
        {
            var directory = (int)BinaryPrimitives.ReadUInt32BigEndian(collection.AsSpan(12 + 4 * faceIndex));
            var tableCount = BinaryPrimitives.ReadUInt16BigEndian(collection.AsSpan(directory + 4));
            for (var i = 0; i < tableCount; i++)
            {
                var entry = directory + 12 + 16 * i;
                if (Encoding.ASCII.GetString(collection, entry, 4) == tag)
                    return entry;
            }

            throw new InvalidOperationException($"Face {faceIndex} has no '{tag}' table.");
        }

        [Fact]
        public void LoadDescription_ReadsWhetherAFaceIsFixedPitch()
        {
            // Source Code Pro is a monospaced face; Source Sans 3 is proportional. Read from the post table, so a face of a
            // collection answers for itself.
            using var stream = new MemoryStream(Collection());

            Assert.False(TtfFontDescription.LoadDescription(stream, 0).IsFixedPitch);
            Assert.True(TtfFontDescription.LoadDescription(stream, 1).IsFixedPitch);
        }

        [Theory]
        [InlineData(16, false, true)]
        [InlineData(15, false, false)]
        [InlineData(16, true, false)]
        public void LoadDescription_ReadsIsFixedPitch_OnlyFromAPostTableThatHoldsIt(int length, bool atEndOfFile, bool expected)
        {
            // Source Code Pro is monospaced. Its post table entry is cut to `length` bytes, or moved so it runs past the end of the
            // file; a table too short to hold isFixedPitch reads as proportional rather than throwing.
            var bytes = (byte[])_code.Clone();
            var numTables = System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(4));
            var entry = Enumerable.Range(0, numTables).Select(i => 12 + (16 * i)).Single(e => Encoding.ASCII.GetString(bytes, e, 4) == "post");
            if (atEndOfFile)
                System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(entry + 8), (uint)(bytes.Length - 15));
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(entry + 12), (uint)length);

            Assert.Equal(expected, TtfFontDescription.LoadDescription(new MemoryStream(bytes)).IsFixedPitch);
        }

        [Fact]
        public void PreferredFamilyOrder_PutsProportionalFamiliesFirst_ThenOrdersByFileAndFaceIndex()
        {
            var collection = Write("z-pair.ttc", SyntheticFontCollection.Build(_code, _sans));
            var plain = Write("a-plain.otf", _code);

            var faces = new[] { plain, collection }
                .SelectMany(path => TtfFontDescription.LoadDescriptions(path).Select(f => (path, f.FaceIndex, f.Description)))
                .ToList();

            var sansFamily = TtfFontDescription.LoadDescription(new MemoryStream(_sans)).FontFamilyInvariantCulture;
            var codeFamily = TtfFontDescription.LoadDescription(new MemoryStream(_code)).FontFamilyInvariantCulture;

            // The monospaced family comes first by file and by face index, and still goes last.
            Assert.Equal([sansFamily, codeFamily], FontResolver.PreferredFamilyOrder(faces));
            // Discovery order does not matter: the same faces handed over the other way round give the same answer.
            Assert.Equal([sansFamily, codeFamily], FontResolver.PreferredFamilyOrder(Enumerable.Reverse(faces)));

            // Among proportional families: the file that sorts first by path, then the lower face index.
            var sans = TtfFontDescription.LoadDescription(new MemoryStream(_sans));
            (string, int, TtfFontDescription) Face(string path, int index, string family, bool fixedPitch = false) =>
                (path, index, sans with { FontFamilyInvariantCulture = family, IsFixedPitch = fixedPitch });
            Assert.Equal(
                ["C", "A", "B"],
                FontResolver.PreferredFamilyOrder([Face("/fonts/z.ttf", 0, "B"), Face("/fonts/a.ttc", 1, "A"), Face("/fonts/a.ttc", 0, "C")]));

            // A family with any proportional face is proportional, wherever its monospaced faces sort.
            Assert.Equal(
                ["M", "P"],
                FontResolver.PreferredFamilyOrder([Face("/fonts/a.ttf", 0, "M", fixedPitch: true), Face("/fonts/b.ttf", 0, "M"), Face("/fonts/c.ttf", 0, "P")]));

            // A family sorts by its first face by file and face index, not by the face it was found with first.
            Assert.Equal(
                ["D", "E"],
                FontResolver.PreferredFamilyOrder([Face("/fonts/z.ttf", 0, "D"), Face("/fonts/m.ttf", 0, "E"), Face("/fonts/a.ttf", 0, "D")]));
            Assert.Equal(
                ["F", "G"],
                FontResolver.PreferredFamilyOrder([Face("/fonts/m.ttc", 3, "F"), Face("/fonts/m.ttc", 1, "G"), Face("/fonts/m.ttc", 0, "F")]));
        }

        [Fact]
        public void LatinStandInFirst_MovesTheFirstFamilyThatCoversLatin_ToTheFront()
        {
            // A stand-in for text nobody gave a font draws Latin above all: Noto Sans Arabic sorting first must not make it the default.
            string[] order = ["Noto Sans Arabic", "Noto Sans Hebrew", "Noto Sans", "Noto Serif"];
            var asked = new List<string>();
            bool CoversLatin(string family) { asked.Add(family); return family is "Noto Sans" or "Noto Serif"; }

            Assert.Equal(["Noto Sans", "Noto Sans Arabic", "Noto Sans Hebrew", "Noto Serif"], FontResolver.LatinStandInFirst(order, CoversLatin));
            // Only the families up to the first that covers Latin are read.
            Assert.Equal(["Noto Sans Arabic", "Noto Sans Hebrew", "Noto Sans"], asked);
        }

        [Fact]
        public void LatinStandInFirst_KeepsTheOrder_WhenTheFirstFamilyCoversLatin_OrNoneDoes()
        {
            string[] order = ["A", "B", "C"];

            Assert.Equal(order, FontResolver.LatinStandInFirst(order, _ => true));
            Assert.Equal(order, FontResolver.LatinStandInFirst(order, _ => false));
            Assert.Empty(FontResolver.LatinStandInFirst([], _ => true));
        }

        [Theory]
        [InlineData(0x41, 0x5A, 0x61, 0x7A, true)]
        [InlineData(0x20, 0x7E, 0, 0, true)]
        [InlineData(0x41, 0x5A, 0, 0, false)]
        [InlineData(0x600, 0x6FF, 0, 0, false)]
        [InlineData(0x42, 0x7A, 0, 0, false)]
        [InlineData(0x41, 0x59, 0x61, 0x7A, false)]
        [InlineData(0x41, 0x5A, 0x62, 0x7A, false)]
        [InlineData(0x41, 0x5A, 0x61, 0x79, false)]
        public void CoversBasicLatinLetters_NeedsEveryAsciiLetter(int start1, int end1, int start2, int end2, bool expected)
        {
            List<RuneInterval> coverage = [new(new Rune(start1), new Rune(end1))];
            if (end2 > 0)
                coverage.Add(new(new Rune(start2), new Rune(end2)));

            Assert.Equal(expected, FontResolver.CoversBasicLatinLetters(coverage));
        }

        [Fact]
        public void ResolveFace_ForAnUnknownFamily_TakesTheFirstSystemFamilyInTheStandInOrder()
        {
            // Machine-independent: whatever fonts are installed, the stand-in is the front of the same order the default font is
            // taken from, not whichever family a dictionary lists first.
            var first = FontResolver.SystemFamilyDisplayNames.FirstOrDefault();
            if (first is null)
                return;

            var resolver = new FontResolver();
            var request = new FaceRequest(400, false, 100);

            Assert.Equal(resolver.ResolveFace(first, request).FaceName, resolver.ResolveFace("No Such Family 7f3e", request).FaceName);
        }

        [Fact]
        public void CoverageCoversLatin_IsFalse_WhenReadingTheCoverageThrows()
        {
            // The order is built once and kept, so one installed font whose cmap cannot be parsed must not fail every
            // later request for it.
            Assert.False(FontResolver.CoverageCoversLatin(() => throw new IndexOutOfRangeException()));
            Assert.True(FontResolver.CoverageCoversLatin(() => [new RuneInterval(new Rune('A'), new Rune('z'))]));
        }

        [Fact]
        public void ParseSystemFonts_FindsEveryFaceOfACollection_AndRemembersWhichFaceIsWhich()
        {
            var collection = Write("system.ttc", Collection());
            var plain = Write("plain.ttf", _sans);

            var (paths, families) = FontResolver.ParseSystemFonts([collection, plain]);

            var codeName = FaceName(_code);
            Assert.Equal((collection, 1), paths[codeName]);
            // The face name Source Sans 3 has in both files resolves to the first file that named it.
            Assert.Equal((collection, 0), paths[FaceName(_sans)]);

            var codeFamily = TtfFontDescription.LoadDescription(new MemoryStream(_code)).FontFamilyInvariantCulture.ToLowerInvariant();
            var sansFamily = TtfFontDescription.LoadDescription(new MemoryStream(_sans)).FontFamilyInvariantCulture.ToLowerInvariant();
            Assert.Contains(codeFamily, families.Keys);
            Assert.Contains(sansFamily, families.Keys);
        }

        [Fact]
        public void ParseSystemFonts_SkipsAnUnreadableFile_AndKeepsTheOthers()
        {
            var garbage = Write("garbage.ttc", Encoding.ASCII.GetBytes("ttcf-not-really-a-font"));
            var good = Write("good.ttc", Collection());

            var (paths, _) = FontResolver.ParseSystemFonts([garbage, good]);

            Assert.Contains(FaceName(_code), paths.Keys);
        }

        [Fact]
        public void LoadSystemFontBytes_GivesAStandaloneFont_ForAFaceOfACollectionAndTheFileItselfForAnOrdinaryFont()
        {
            var collection = Write("system.ttc", Collection());
            var plain = Write("plain.ttf", _sans);

            var face = FontResolver.LoadSystemFontBytes(collection, 1);
            Assert.False(SfntCollection.IsCollection(face));
            Assert.Equal(FaceName(_code), FaceName(face));

            Assert.Equal(_sans, FontResolver.LoadSystemFontBytes(plain, 0));
        }

        [Fact]
        public void GetFontFiles_FindsCollectionsAlongsideOrdinaryFonts_AndOrdersThemLast()
        {
            Write("a.ttf", _sans);
            Write("b.otf", _code);
            Write("c.ttc", Collection());
            Write("d.otc", Collection());
            Write("notes.txt", []);

            var files = FontResolver.GetFontFiles(_directory).Select(f => Path.GetFileName(f)!).ToArray();

            Assert.Equal(["a.ttf", "b.otf", "c.ttc", "d.otc"], files);
        }

        [Fact]
        public void OnWindows_CambriaMath_IsDiscoveredFromCambriaTtc()
        {
            // Windows ships Cambria Math only inside cambria.ttc - the font the math generic's Windows
            // chain names. Skipped (returns) anywhere else, as this project does for host-dependent facts.
            var cambria = Path.Combine(Environment.ExpandEnvironmentVariables(@"%SystemRoot%\Fonts"), "cambria.ttc");
            if (!OperatingSystem.IsWindows() || !File.Exists(cambria))
                return;

            var resolver = new FontResolver { NullIfFontNotFound = true };
            var face = resolver.ResolveTypeface("Cambria Math", 400, false);

            Assert.NotNull(face);
            var bytes = resolver.GetFont(face.FaceName);
            Assert.False(SfntCollection.IsCollection(bytes));
            Assert.True(FontFileData.GetOrCreateFrom(bytes).Fontface.math?.Table != null, "Cambria Math should carry a MATH table");
        }
    }
}
