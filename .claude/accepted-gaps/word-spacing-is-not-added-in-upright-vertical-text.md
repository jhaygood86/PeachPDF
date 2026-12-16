# word-spacing is not added in upright vertical text

CSS Text 3 §7.1 adds `word-spacing` to every word-separator character, in any writing mode. In a vertical writing mode under
`text-orientation: upright` (or an upright script under `mixed`), a word is measured and drawn one character per cell
(`CssLayoutEngine`'s upright natural size, `FragmentPainter.EnumerateUprightGlyphPlacements`), and neither adds the spacing after a
preserved space or a no-break space inside the word, so those keep one cell. Horizontal and sideways text add it (#2561); upright was left
out because it needs the same change in both places along the column and had no report or test behind it. The two places agree, so
nothing is drawn outside its box.

Tracking issue: not yet filed.
