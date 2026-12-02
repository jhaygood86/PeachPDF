# Letter-spacing on kerned words (#2524)

A word with GPOS deltas is shown one glyph at a time, each at an absolute `Td` (`PdfGraphicsRenderer.DrawPositionedGlyphs`).
`Tc` (how letter-spacing is written for an ordinary `Tj` run) cannot move a glyph placed by an absolute `Td`, so kerned words
were drawn without letter-spacing while layout counted `CountShapedGlyphs * letter-spacing` in their width: with a negative
spacing the word overran the next one. The pen advance in that path now adds the spacing per glyph.

Test: `WordSeparatorPdfOutputTests.LetterSpacing_MovesEachGlyphOfAKernedWord` (fails without the change).
Any new per-glyph placement path must add letter-spacing to its pen itself.
