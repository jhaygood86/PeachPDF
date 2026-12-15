# CFF subsets hold only the glyphs used

Before: the CFF table embedded for a CID-keyed font (Noto Sans CJK and the like) had a slot for every glyph of the typeface, so a glyph's
position in the table was its glyph index, and a document drawing a few characters still carried some 340 KB for each weight.

Now: the table holds the notdef glyph and the glyphs drawn, and the charset gives each one its glyph index as its CID. PDF output draws and
extracts the same. Code that takes `ExportedFont.Data` from `TypefaceExporter.ExportSubset` when `Format` is `CompactFontFormat` must look
glyphs up by CID through the charset, not by position.
