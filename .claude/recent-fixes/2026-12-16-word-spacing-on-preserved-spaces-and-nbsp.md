# word-spacing widens preserved spaces and no-break spaces (#2561)

**What was wrong.** `word-spacing` was only ever added to the *gap between two words* (`CssUtils.WhiteSpace`, the collapsed space a
`CssRect.HasSpaceAfter` stands for). A space that `white-space: pre`/`pre-wrap` keeps and every `&nbsp;` are characters *inside* a word's
text, measured by shaping that text, so they kept their natural width. CSS Text 3 §7.1 adds the spacing to every word-separator character
left after white-space processing, U+0020 and U+00A0 among them.

**The load-bearing idea.** Two halves that must agree:
- **Measurement:** `CssBox.WordSeparatorSpacing(text, styleSource)` = separators × `DerivedStyle.ActualAddedWordSpacing` (the declared part of
  `ActualWordSpacing`, kept beside it by `MeasureWordSpacing`), added at every place a word's width is measured from its text:
  `MeasureWordsSize`, the `::first-line` re-measure (with the first-line style's own spacing), `RemeasureWordsTail`, the tab expansion in
  `FlowBox`, the overflow-wrap/hyphenation split measure, and the sideways vertical natural size.
- **Paint:** no `Canvas` has a word-spacing parameter (only one letter spacing per run), and adding one would touch every backend's public
  API. `FragmentPainter.DrawSpacedRun` instead draws the word as pieces that each end in a separator, each moved along by the spacing of the
  separators before it, with shadows, stroke and emphasis per piece, horizontally and sideways inside the rotation. A word with no separator
  or no declared spacing takes the old single `DrawString` path, so ordinary text is drawn exactly as before.

**Found by the review pass and fixed.** A preserved tab is expanded into filler spaces up to its stop (`CssBox.ExpandTabs`), and spacing
those pushed every tab past its stop: a word holding a tab (`CssBox.HoldsTab`) now gets no added spacing, measured or drawn, and the tab
site in `FlowBox` adds none. Skip-ink measured the descender crossings of a spaced `&nbsp;` word from the unspaced run, so the gaps sat one
word-spacing to the left of the glyphs: `FragmentPainter.InkCrossings` now measures each `SpacedPieces` piece where it is drawn. In `pre`
text each space ends its own word, so only `&nbsp;` words were affected; a first pixel test written with `pre` text passed without the fix.

**Deliberately not done.** The real spaces in a word that also holds a tab keep their natural width. `background-clip: text`
(`BuildTextClipPath`) and `DecorationContent` still read a spaced word's outline as one unspaced run. Upright vertical text (`text-orientation: upright`) is measured and drawn one character per cell with no
spacing on either side, so it stays consistent; separators there get no added spacing. The selection/highlight and text-overflow paths
measure sub-ranges without the spacing, so a selection highlight over spaced `&nbsp;` text can sit slightly off.

**Evidence.** `WordSpacingSeparatorTests` (11, engine: width with `word-spacing: 10pt` minus width without, so kerning cancels; nowrap,
pre, pre-wrap, `&nbsp;` in three modes, runs of spaces, negative spacing, `::first-line`, sideways vertical) and
`WordSpacingSeparatorPaintTests` (2, pixels). With the change disabled 8 of the first 10 layout tests and both pixel tests fail; the 2 that pass are ordinary
`nowrap` spaces (which already worked) and a word with no separator. The sideways vertical test was added afterwards and not run with the
change disabled.

**Found by the public-API coverage tests.** `MeasureOverflowWrapWord` set a piece's width with the spacing but returned it without,
and that return is what the `overflow-wrap` break search compares with the space left, so a spaced word was broken too late and drawn
past its box (162px in an 80px box). It returns the spaced width now (`AWordBrokenByOverflowWrap_IsMeasuredWithItsSpacing`, failed before).

**From the #2634 review.** A negative `word-spacing` made a word holding separators measure below zero (`a&nbsp;&nbsp;&nbsp;b` at -30px: -44pt), and
a box with a negative width is never painted, so the word vanished where main drew it. `CssBox.WithWordSeparatorSpacing` adds the spacing and clamps
at zero; the pieces are still drawn at their negative offsets, so the letters overlap as in browsers. All seven §7.1 separators are handled now
(`WordSeparators`: one `SearchValues<char>` over the BMP ones and the two high surrogates the supplementary ones start with, the low surrogate
checked after), where only U+0020 and U+00A0 were.
