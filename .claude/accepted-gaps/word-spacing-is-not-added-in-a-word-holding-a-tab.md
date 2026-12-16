# word-spacing is not added to the spaces of a word that holds a preserved tab

CSS Text 3 §7.1 adds `word-spacing` to every word-separator character, and #2561 made that true for spaces `white-space: pre`/`pre-wrap`
keeps and for no-break spaces. A word that also holds a preserved tab is left out (`CssBox.HoldsTab`): `CssBox.ExpandTabs` turns the tab
into filler U+0020 spaces up to its tab stop, the word's text no longer tells those from real spaces, and spacing the fillers pushed every
tab past its stop. So the real spaces in such a word keep their natural width.

Related, and older than #2561: CSS Text 3 §4.2 says a number `tab-size` is measured in spaces that include the space's `word-spacing` and
`letter-spacing`; `ExpandTabs` measures the plain space.

The fix for both: expand a tab into one advance of its own (not filler spaces), so the word's real spaces can be told apart and spaced, and
measure the tab stop from the spaced space width.

Tracking issue: not yet filed.
