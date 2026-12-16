# background-clip: text clips a word with spaced separators as if it were not spaced

A word whose text holds a no-break space is drawn in pieces moved apart by `word-spacing` (CSS Text 3 §7.1; `FragmentPainter.DrawSpacedRun`,
#2561). `background-clip: text` builds its clip from the glyph outlines of the whole word as one run (`FragmentPainter.BuildTextClipPath` /
`CollectRotatedWord`), so after the first separator the clip sits one word-spacing per separator to the left of where the glyphs are drawn,
and the background shows through the wrong shapes. The fix is the one skip-ink got (`InkCrossings` over `SpacedPieces`): build the outline
piece by piece. Left out of #2561 as rare (`&nbsp;` together with `word-spacing` and `background-clip: text`).

Tracking issue: not yet filed.
