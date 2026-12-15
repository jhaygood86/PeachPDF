namespace PeachDrawing.Text.Export
{
    /// <summary>
    /// What the bytes of an <see cref="ExportedFont"/> are.
    /// </summary>
    public enum ExportedFontFormat
    {
        /// <summary>An OpenType font file: the outlines (TrueType, CFF or CFF2) with the tables that map characters to them.</summary>
        OpenType,

        /// <summary>
        /// The bare Compact Font Format table of a CID-keyed CFF font, which is what a <c>CIDFontType0</c> descendant carries. The
        /// charset gives each glyph the index it had in the typeface as its CID; its position in the table is not that index.
        /// </summary>
        CompactFontFormat,
    }
}
