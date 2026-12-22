# word-spacing beside tabs, in upright text and in text clips (#2629, #2630, #2631)

The three places #2561 left out ([2026-12-16-word-spacing-widens-preserved-spaces-and-nbsp.md](2026-12-16-word-spacing-widens-preserved-spaces-and-nbsp.md)).

**Tabs (#2630).** The issue assumed a word could hold letters and a tab (`a b<tab>c d`). It cannot: `AppendWordsFromText` puts every run of preserved
white space in a word of its own, so a word holding a tab has no ink, and only its *width* matters. `CssBox.ExpandTabs` now returns that width
beside the text: each real space with its letter and word spacing, each tab exactly up to its stop. The filler spaces in the text only
approximate it (they are there because a font has no tab glyph) and are never measured. `CssRectWord.TabAdvance` keeps the width for the sideways vertical
natural size, which used to measure the fillers. A number `tab-size` counts spaces with both spacings (CSS Text 3 §4.2), and a stop closer than half
a `ch` is passed over, as §4.2 says. Side effect wanted by the spec: the text after a tab starts exactly on the stop, where it used to be off by up to half a
space (the filler count was rounded), and `letter-spacing` no longer pushes it past.

**Upright vertical text (#2631).** The column is stepped in three places that must agree: `CssLayoutEngine.NaturalWordSize` (measure),
`FragmentPainter.EnumerateUprightGlyphPlacements` (paint, emphasis marks and the text clip) and `MeasureRunExtent` (`text-overflow`).

**`background-clip: text` (#2629).** `BuildTextClipPath` outlines a spaced word piece by piece (`WordOutlines` over `SpacedPieces`).

**Found by the tests.** `Canvas.GetTextOutline` returns null for a run with no ink, and the clip took any null as "this font has no outlines" and
painted the whole border box. So upright text with a space, and preserved white space (`<pre>` with `background-clip: text`), filled their box
already; piece by piece, `a&nbsp;&nbsp;b` would have started to. A run of white space is now nothing to clip to (`NoteMissingOutline`).

**Found by reading.** `text-overflow: ellipsis` measured the kept part of a spaced word without the spacing it is drawn with, so the ellipsis was drawn
over the text. `MeasureRunExtent` takes the word and adds it.
