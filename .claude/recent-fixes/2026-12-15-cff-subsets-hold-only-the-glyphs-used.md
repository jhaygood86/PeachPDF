# CFF subsets hold only the glyphs used

A subset of a CID-keyed CFF font kept every `CharStrings` slot (a one-byte `endchar` for a glyph nobody drew), an identity charset of
every glyph, and every subroutine (a one-byte `return` for the unused). On Noto Sans CJK JP Regular with 23 glyphs that was 541,112 bytes,
346,781 deflated, of which the outlines drawn were a few kilobytes. `CffSubsetter` now writes 7,680 bytes, 6,717 deflated.

- **The charset carries the old glyph index.** The kept glyphs are packed in order and the charset gives each its index in the typeface as
  its CID. A `CIDFontType0C` program is addressed by CID, so the content stream, `/W`, ToUnicode and `/CIDSet` did not change. Code that
  reads such a subset must go through the charset: position in `CharStrings` is no longer the glyph index.
- **Subroutines are written into the glyphs that call them** (`CffCharstringInliner`), not renumbered and not replaced by placeholders. The
  18 font dictionaries of Noto Sans CJK have 45,206 local subroutines between them, so even a one-byte placeholder each, with its INDEX
  offset, outweighs the outlines of a short document.
- **The old form is the fallback.** If one glyph cannot be followed, or the inlined glyphs would take more than the original charstrings plus
  every subroutine of the font dictionaries they use, the charstrings and subroutines are copied verbatim. Each call also costs one from that
  budget, and all the glyphs share it: with a budget that started again for each glyph, a 9 MB font of subroutines that call each other and
  draw nothing (19 KB deflated) took 117 seconds.
- **The Top DICT gets a `charset` operator when it has none.** Such a font breaks the CFF specification, and it drew correctly before
  because a viewer then takes a glyph's position for its CID. Positions have changed, so the same font would lose its text.
- **A name-keyed CFF font still keeps its slots.** Its charset names glyphs rather than giving them CIDs, and the PDF addresses them by
  position. Nothing exports one today (`TypefaceExporter` hands it over whole).
- **`StaticCffFontBuilder` (CFF2) is unchanged** and still writes an empty slot for each unused glyph.
- Evidence: `CffCidSubsetTests`, `CffCharstringInlinerTests` and
  `WrittenCidKeyedCff_HoldsTheGlyphTheTextNames_UnderTheCidTheTextWrites`. FreeType and fontTools read the same outlines from subsets of
  the four Noto CJK fonts as from the fonts. PDFium, MuPDF, Ghostscript and Poppler draw 120 CJK documents the same as before, and every
  showcase renders the same.
