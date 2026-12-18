# A CFF subset reads the font in place

Every document with a CID-keyed CFF font copied the whole `CFF ` table before subsetting it, and then copied the subroutine INDEXes of every
font dictionary it used. For a face of Noto Sans CJK the table is 15.4 MB, so writing a few characters of Japanese allocated about 18 MB on the
large object heap each time. `CffSubsetter` now reads the table where it is in the font's bytes.

- **The table is passed as a slice, not as the file and an offset**, so an offset that points past the table still fails instead of
  reading the table after it.
- **A subroutine INDEX is copied only when it is written**, which is when the subset keeps its subroutines.
- **What was sized by the source's glyph count is smaller**: the private dictionary of each glyph is kept for the glyphs of the subset only, the
  FDSelect as bytes, and `CffIndex.Read` fills one array of offsets instead of two.
- Evidence: `CffCidSubsetTests` (`ExportingASubset_DoesNotCopyTheTypefacesTable`, `ATableInsideAFontFile_IsSubsetWithoutBeingCopied`
  and `SubroutinesNoGlyphNeeds_AreNotCopied`). A one-page
  Japanese document went from 25 MB allocated to 8 MB. Six one-page documents in different scripts give the same PDFs as before apart
  from the random subset tags.
