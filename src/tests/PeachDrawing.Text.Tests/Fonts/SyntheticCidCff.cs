using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using PeachDrawing.Text.Internal.Fonts.OpenType;

namespace PeachDrawing.Text.Tests.Fonts
{
    /// <summary>
    /// A CID-keyed CFF built from its parts. <see cref="SyntheticCff"/> has one with two fixed glyphs; subsetting needs a say in the
    /// glyphs, the subroutines and which font dictionary each glyph uses.
    /// </summary>
    internal static class SyntheticCidCff
    {
        /// <summary>One font dictionary: its local subroutines, and a <c>nominalWidthX</c> that tells its private dictionary from the others.</summary>
        internal sealed record FontDict(int NominalWidth, params byte[][] LocalSubrs);

        /// <summary>The number that calls subroutine 0 of an INDEX with fewer than 1240 entries, as a charstring writes it.</summary>
        internal const byte FirstSubr = 32;

        internal static byte[] Build(byte[][] glyphs, FontDict[] fontDicts, byte[] fdOfGlyph, params byte[][] globalSubrs) =>
            Build(glyphs, fontDicts, fdOfGlyph, globalSubrs, namesItsCharset: true);

        /// <summary>The same font; with <paramref name="namesItsCharset"/> false its Top DICT does not say where the charset is.</summary>
        internal static byte[] Build(byte[][] glyphs, FontDict[] fontDicts, byte[] fdOfGlyph, byte[][] globalSubrs, bool namesItsCharset)
        {
            byte[] name = Index([Encoding.ASCII.GetBytes("Cid")]);
            byte[] strings = Index([Encoding.ASCII.GetBytes("Adobe"), Encoding.ASCII.GetBytes("Identity")]);
            byte[] globals = Index(globalSubrs);
            byte[] charStrings = Index(glyphs);
            byte[] fdSelect = [0, .. fdOfGlyph];

            // A charset that is not the identity, as in a real CJK font: glyph n is CID 1000 + n.
            byte[] charset = [2, 0x03, 0xE9, .. U16(glyphs.Length - 2)];

            var privateDicts = fontDicts.Select(PrivateDict).ToArray();
            var privates = fontDicts.Select((fd, i) => fd.LocalSubrs.Length == 0 ? privateDicts[i] : [.. privateDicts[i], .. Index(fd.LocalSubrs)]).ToArray();

            byte[] TopDict(int charsetAt, int fdSelectAt, int charStringsAt, int fdArrayAt) =>
            [
                .. Int(391), .. Int(392), .. Int(0), 12, 30,
                .. namesItsCharset ? (byte[])[.. Int(charsetAt), 15] : [], .. Int(fdSelectAt), 12, 37, .. Int(charStringsAt), 17, .. Int(fdArrayAt), 12, 36,
            ];

            byte[] FontDicts(int at)
            {
                var dicts = new List<byte[]>();
                for (var i = 0; i < privates.Length; i++)
                {
                    dicts.Add([.. Int(privateDicts[i].Length), .. Int(at), 18]);
                    at += privates[i].Length;
                }

                return Index(dicts);
            }

            int charsetAt = 4 + name.Length + Index([TopDict(0, 0, 0, 0)]).Length + strings.Length + globals.Length;
            int fdSelectAt = charsetAt + charset.Length;
            int charStringsAt = fdSelectAt + fdSelect.Length;
            int fdArrayAt = charStringsAt + charStrings.Length;
            byte[] fdArray = FontDicts(fdArrayAt + FontDicts(0).Length);

            return
            [
                1, 0, 4, 4, .. name, .. Index([TopDict(charsetAt, fdSelectAt, charStringsAt, fdArrayAt)]), .. strings, .. globals,
                .. charset, .. fdSelect, .. charStrings, .. fdArray, .. privates.SelectMany(p => p),
            ];
        }

        /// <summary>A CFF INDEX, with four byte offsets.</summary>
        internal static byte[] Index(IReadOnlyCollection<byte[]> items)
        {
            if (items.Count == 0)
                return [0, 0];

            var offset = 1;
            List<byte> bytes = [.. U16(items.Count), 4, .. Int(offset)[1..]];

            foreach (byte[] item in items)
            {
                offset += item.Length;
                bytes.AddRange(Int(offset)[1..]);
            }

            return [.. bytes, .. items.SelectMany(item => item)];
        }

        internal static CffIndex ReadIndex(params byte[][] items)
        {
            var pos = 0;
            return CffIndex.Read(Index(items), ref pos);
        }

        /// <summary>The <c>nominalWidthX</c>, and where the local subroutines are when there are any: right after the twelve bytes of this.</summary>
        private static byte[] PrivateDict(FontDict fd) =>
            fd.LocalSubrs.Length == 0 ? [.. Int(fd.NominalWidth), 21] : [.. Int(fd.NominalWidth), 21, .. Int(12), 19];

        /// <summary>A DICT integer in the five byte form.</summary>
        private static byte[] Int(int value) => [29, (byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];

        private static byte[] U16(int value) => [(byte)(value >> 8), (byte)value];
    }

    /// <summary>Reads a CID-keyed CFF the way a PDF viewer does: by CID, through the charset.</summary>
    internal sealed class CidCffReader
    {
        private readonly byte[] _cff;
        private readonly CffDict _top;

        internal CidCffReader(byte[] cff)
        {
            _cff = cff;
            Table = new CffTable(cff, 0);
            Assert.True(Table.IsSupported);
            Assert.True(Table.IsCidKeyed);

            int pos = cff[2];
            CffIndex.Read(cff, ref pos);
            var top = CffIndex.Read(cff, ref pos);
            _top = CffDict.Parse(cff, top.StartOffset(0), top.EndOffset(0));
            TopDictLength = top.EndOffset(0) - top.StartOffset(0);

            CharsetFormat = cff[Offset(15)];
            GlyphOfCid = ReadCharset(Offset(15), Table.CharStrings.Count);
        }

        internal CffTable Table { get; }

        internal int TopDictLength { get; }

        internal int CharsetFormat { get; }

        internal Dictionary<int, int> GlyphOfCid { get; }

        internal int FontDictCount => FontDictArray.Count;

        internal byte[] Charstring(int cid) => Table.CharStrings[GlyphOfCid[cid]].ToArray();

        /// <summary>The <c>nominalWidthX</c> a viewer reads for the glyph: that of the font dictionary FDSelect names.</summary>
        internal int NominalWidth(int cid)
        {
            var (at, length) = PrivateDict(cid);
            Assert.True(CffDict.Parse(_cff, at, at + length).TryGet(21, out double[] width));
            return (int)width[0];
        }

        /// <summary>Where the private dictionary the glyph is drawn with is, and how long its font dictionary says it is.</summary>
        internal (int At, int Length) PrivateDict(int cid)
        {
            int fdSelect = Offset(1237);
            Assert.Equal(0, _cff[fdSelect]);

            int fd = _cff[fdSelect + 1 + GlyphOfCid[cid]];
            var array = FontDictArray;
            Assert.True(CffDict.Parse(_cff, array.StartOffset(fd), array.EndOffset(fd)).TryGet(18, out double[] at));
            return ((int)at[1], (int)at[0]);
        }

        /// <summary>The path of the glyph, as text; empty when it draws nothing.</summary>
        internal string Outline(int cid) => Outline(Table, GlyphOfCid[cid]);

        internal static string Outline(CffTable table, int glyph)
        {
            if (!Type2CharstringInterpreter.TryGetGlyphOutline(table, glyph, out var outline))
                return "";

            var path = new StringBuilder();
            foreach (var contour in outline.Contours)
            {
                path.Append(CultureInfo.InvariantCulture, $"M {contour.Start.X} {contour.Start.Y} ");
                foreach (var s in contour.Segments)
                {
                    if (s.IsCubic)
                        path.Append(CultureInfo.InvariantCulture, $"C {s.Control1.X} {s.Control1.Y} {s.Control2.X} {s.Control2.Y} {s.End.X} {s.End.Y} ");
                    else
                        path.Append(CultureInfo.InvariantCulture, $"L {s.End.X} {s.End.Y} ");
                }
            }

            return path.ToString();
        }

        private CffIndex FontDictArray
        {
            get
            {
                int pos = Offset(1236);
                return CffIndex.Read(_cff, ref pos);
            }
        }

        private int Offset(int op)
        {
            Assert.True(_top.TryGet(op, out double[] operands));
            return (int)operands[0];
        }

        private Dictionary<int, int> ReadCharset(int at, int glyphCount)
        {
            var glyphs = new Dictionary<int, int> { [0] = 0 };
            int format = _cff[at++];

            while (glyphs.Count < glyphCount)
            {
                int cid = CffIndex.ReadU16(_cff, ref at);
                int left = format switch
                {
                    0 => 0,
                    2 => CffIndex.ReadU16(_cff, ref at),
                    _ => throw new InvalidOperationException($"Charset format {format}."),
                };

                for (; left >= 0; left--)
                    glyphs.Add(cid++, glyphs.Count);
            }

            Assert.Equal(glyphCount, glyphs.Count);
            return glyphs;
        }
    }
}
