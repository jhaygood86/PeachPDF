using PeachDrawing.Core;
using System.Linq;
//
// Authors:
//   Stefan Lange
//
// Copyright (c) 2005-2016 empira Software GmbH, Cologne Area (Germany)
//
// https://www.pdfsharp.com/
// http://sourceforge.net/projects/pdfsharp
//
// Permission is hereby granted, free of charge, to any person obtaining a
// copy of this software and associated documentation files (the "Software"),
// to deal in the Software without restriction, including without limitation
// the rights to use, copy, modify, merge, publish, distribute, sublicense,
// and/or sell copies of the Software, and to permit persons to whom the
// Software is furnished to do so, subject to the following conditions:
//
// The above copyright notice and this permission notice shall be included
// in all copies or substantial portions of the Software.
//
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
// IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
// FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL
// THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
// LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING
// FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER 
// DEALINGS IN THE SOFTWARE.

using PeachDrawing.PDF.Engine.Drawing;
using PeachDrawing.Text.Export;
using PeachDrawing.PDF.Engine.Filters;

namespace PeachDrawing.PDF.Engine.Advanced;

/// <summary>
/// Represents a CIDFont dictionary.
/// </summary>
internal sealed class PdfCidFont : PdfFont
{
    public PdfCidFont(PdfDocument document)
        : base(document)
    { }

    public PdfCidFont(PdfDocument document, PdfFontDescriptor fontDescriptor)
        : base(document)
    {
        Elements.SetName(Keys.Type, "/Font");
        Elements.SetName(Keys.Subtype, "/CIDFontType2");
        PdfDictionary cid = new();
        cid.Elements.SetString("/Ordering", "Identity");
        cid.Elements.SetString("/Registry", "Adobe");
        cid.Elements.SetInteger("/Supplement", 0);
        Elements.SetValue(Keys.CIDSystemInfo, cid);

        // Identity for a CIDFontType2 descendant, written explicitly (not left to the /Identity default) -
        // required for PDF/A (ISO 19005-2 §6.2.11.3 / ISO 32000-1 Table 117), which does not allow
        // relying on a key's spec-default value being absent. This is also the semantically correct
        // value, not just the spec-legal default: OpenTypeFontface.CreateFontSubSet (the only place
        // this class's embedded font data comes from) never renumbers glyph indices when building a
        // subset - it keeps every original glyph's slot (zeroing out the ones that go unused), so a
        // CID written into the content stream always equals its own glyph index in the embedded font.
        Elements.SetName(Keys.CIDToGIDMap, "/Identity");

        FontDescriptor = fontDescriptor;
        // ReSharper disable once DoNotCallOverridableMethodsInConstructor
        Owner._irefTable.Add(fontDescriptor);
        Elements[Keys.FontDescriptor] = fontDescriptor.RequiredReference;

    }

    /// <summary>
    /// Writes the <c>/CIDToGIDMap</c> stream a font needs once some glyph is drawn with a code of its own (see
    /// <see cref="CharacterMapInfo.VariantCidToGlyph"/>): every glyph the subset holds keeps its own index as its code, and each variant
    /// code names the glyph it draws.
    /// </summary>
    private void WriteCidToGidMap()
    {
        int length = _characterMapInfo.VariantCidToGlyph.Keys.Max() + 1;
        byte[] map = new byte[length * 2];
        foreach (int glyph in _characterMapInfo.GlyphIndices)
        {
            map[glyph * 2] = (byte)(glyph >> 8);
            map[glyph * 2 + 1] = (byte)glyph;
        }
        foreach (var variant in _characterMapInfo.VariantCidToGlyph)
        {
            map[variant.Key * 2] = (byte)(variant.Value >> 8);
            map[variant.Key * 2 + 1] = (byte)variant.Value;
        }

        PdfDictionary stream = new(Owner);
        Owner.Internals.AddObject(stream);
        if (!Owner.Options.NoCompression)
        {
            map = StreamCompression.Encode(_document.Options, map, out var filter);
            stream.Elements["/Filter"] = new PdfName(filter);
        }
        stream.Elements["/Length"] = new PdfInteger(map.Length);
        stream.CreateStream(map);
        Elements[Keys.CIDToGIDMap] = stream.RequiredReference;
    }

    public string BaseFont
    {
        get => Elements.GetName(Keys.BaseFont);
        set { Elements.SetName(Keys.BaseFont, value); }
    }

    /// <summary>
    /// Prepares the object to get saved.
    /// </summary>
    internal override void PrepareForSave()
    {
        base.PrepareForSave();

        // CID fonts must be always embedded. PDFsharp embedds automatically a subset.
        ExportedFont subSet = TypefaceExporter.ExportSubset(FontDescriptor._typeface, _characterMapInfo.GlyphIndices, keepCharacterMap: false);
        byte[] fontData = subSet.Data.ToArray();
        PdfDictionary fontStream = new(Owner);
        Owner.Internals.AddObject(fontStream);
        bool isCff = subSet.HasCffOutlines;
        if (isCff)
        {
            FontDescriptor.Elements[PdfFontDescriptor.Keys.FontFile3] = fontStream.RequiredReference;
            // A CID-keyed CFF table is the program of a CIDFontType0 descendant, which resolves each CID through the CFF charset.
            // The subsetter gives each glyph it keeps its index in the typeface as its CID, so the glyph indices the content stream
            // writes are the CIDs, and CIDToGIDMap, which only a CIDFontType2 has, is dropped.
            if (subSet.Format == ExportedFontFormat.CompactFontFormat)
            {
                Elements.SetName(Keys.Subtype, "/CIDFontType0");
                Elements.Remove(Keys.CIDToGIDMap);
                fontStream.Elements.SetName("/Subtype", "/CIDFontType0C");
            }
            else
            {
                // A whole face stays a CIDFontType2 with Identity. Its charset maps glyph indices to names or to CIDs the
                // content stream does not write, so a CIDFontType0 descendant would not resolve the glyphs the stream draws.
                fontStream.Elements.SetName("/Subtype", "/OpenType");
            }
        }
        else
        {
            FontDescriptor.Elements[PdfFontDescriptor.Keys.FontFile2] = fontStream.RequiredReference;
            fontStream.Elements["/Length1"] = new PdfInteger(fontData.Length);
        }
        if (_characterMapInfo.VariantCidToGlyph.Count > 0 && !(isCff && subSet.Format == ExportedFontFormat.CompactFontFormat))
            WriteCidToGidMap();

        if (!Owner.Options.NoCompression)
        {
            fontData = StreamCompression.Encode(_document.Options, fontData, out var fontFilter);
            fontStream.Elements["/Filter"] = new PdfName(fontFilter);
        }
        fontStream.Elements["/Length"] = new PdfInteger(fontData.Length);
        fontStream.CreateStream(fontData);

        // ISO 19005-1 (6.3.5) alone requires every CIDFont subset's descriptor to carry a /CIDSet bitmap of the CIDs it
        // holds; PDF/A-2 and later made it optional, so only PDF/A-1 pays for the extra object. A CID is the
        // glyph's index in the typeface (through /CIDToGIDMap, or the charset of a CFF table), and glyph 0 (.notdef) is always part of the subset.
        if (Owner.Options.PdfAConformance is PdfAConformance.PdfA1B or PdfAConformance.PdfA1A)
        {
            var cids = _characterMapInfo.GlyphIndices.Append(0).Concat(_characterMapInfo.VariantCidToGlyph.Keys).ToArray();
            var cidSet = new byte[cids.Max() / 8 + 1];
            foreach (var cid in cids)
                cidSet[cid >> 3] |= (byte)(0x80 >> (cid & 7));

            var cidSetStream = new PdfDictionary(Owner);
            Owner.Internals.AddObject(cidSetStream);
            cidSetStream.Elements["/Length"] = new PdfInteger(cidSet.Length);
            cidSetStream.CreateStream(cidSet);
            FontDescriptor.Elements["/CIDSet"] = cidSetStream.RequiredReference;
        }
    }

    /// <summary>
    /// Predefined keys of this dictionary.
    /// </summary>
    internal new sealed class Keys : PdfFont.Keys
    {
        /// <summary>
        /// (Required) The type of PDF object that this dictionary describes;
        /// must be Font for a CIDFont dictionary.
        /// </summary>
        public new const string Type = "/Type";

        /// <summary>
        /// (Required) The type of CIDFont; CIDFontType0 or CIDFontType2.
        /// </summary>
        public new const string Subtype = "/Subtype";

        /// <summary>
        /// (Required) The PostScript name of the CIDFont. For Type 0 CIDFonts, this
        /// is usually the value of the CIDFontName entry in the CIDFont program. For
        /// Type 2 CIDFonts, it is derived the same way as for a simple TrueType font;
        /// In either case, the name can have a subset prefix if appropriate.
        /// </summary>
        public new const string BaseFont = "/BaseFont";

        /// <summary>
        /// (Required) A dictionary containing entries that define the character collection
        /// of the CIDFont.
        /// </summary>
        public const string CIDSystemInfo = "/CIDSystemInfo";

        /// <summary>
        /// (Required; must be an indirect reference) A font descriptor describing the
        /// CIDFont’s default metrics other than its glyph widths.
        /// </summary>
        public new const string FontDescriptor = "/FontDescriptor";

        /// <summary>
        /// (Optional) The default width for glyphs in the CIDFont.
        /// Default value: 1000.
        /// </summary>
        public const string DW = "/DW";

        /// <summary>
        /// (Optional) A description of the widths for the glyphs in the CIDFont. The
        /// array’s elements have a variable format that can specify individual widths
        /// for consecutive CIDs or one width for a range of CIDs.
        /// Default value: none (the DW value is used for all glyphs).
        /// </summary>
        public const string W = "/W";

        /// <summary>
        /// (Optional; applies only to CIDFonts used for vertical writing) An array of two
        /// numbers specifying the default metrics for vertical writing.
        /// Default value: [880 −1000].
        /// </summary>
        public const string DW2 = "/DW2";

        /// <summary>
        /// (Optional; applies only to CIDFonts used for vertical writing) A description
        /// of the metrics for vertical writing for the glyphs in the CIDFont.
        /// Default value: none (the DW2 value is used for all glyphs).
        /// </summary>
        public const string W2 = "/W2";

        /// <summary>
        /// (Optional; Type 2 CIDFonts only) A specification of the mapping from CIDs
        /// to glyph indices. If the value is a stream, the bytes in the stream contain the
        /// mapping from CIDs to glyph indices: the glyph index for a particular CID
        /// value c is a 2-byte value stored in bytes 2 × c and 2 × c + 1, where the first
        /// byte is the high-order byte. If the value of CIDToGIDMap is a name, it must
        /// be Identity, indicating that the mapping between CIDs and glyph indices is
        /// the identity mapping.
        /// Default value: Identity.
        /// This entry may appear only in a Type 2 CIDFont whose associated True-Type font 
        /// program is embedded in the PDF file.
        /// </summary>
        public const string CIDToGIDMap = "/CIDToGIDMap";

    }
}
