# An empty inline's border and background are painted on its line (#2566)

**What was wrong.** An inline box is painted from its per-line rectangles (`CssLineBox.Rectangles`), and those come from its words
(`BubbleRectangles`). An empty `<span>` places no word, so it had no rectangle. Its padding was reserved on the line, but its border and
background were painted from the box's own `Location`/`Size` instead, which an inline-flowed box never has (see the invariant on inline
boxes having only per-line rectangles): measured in the pixel test, an empty span's bottom border came out at the page's top-left corner,
rows 0-3, columns 0-79, not on the line.

**The load-bearing idea.** The flow records where the empty inline lies along its line (`EmptyInlineSpan` in
`CssLineBox.EmptyInlineSpans`), and the line states its rectangle once it is final (`StateEmptyInlineRectangles`, after
`ApplyVerticalAlignment` and before `ApplyInlineRelativeOffsets`):

- **Along the line**, the span's left border edge is a *place* on the line, recorded and moved exactly as an absolutely positioned box's
  static position is: a `SetAsideBox` anchored to the word before it (or after it, when a space separates them or no word precedes it:
  `WithItsFinalAnchor`, factored out of `AnchorSetAsideBoxes`), then `PlaceOnFinalLine`. So text-align, justification and bidi
  reordering move it without any code of their own. On a line with no word, `PlaceOnWordlessLine` now takes a width.
- **Across the line**, its content area sits on the baseline as a word in its font would (`BaselineY - raise - Ascent`, `font.Height`
  tall), with its vertical padding and border around it, which is exactly where the same span holding a character is drawn.
- The border box's width is measured in `FinalizeFlowBoxExit` as it closes (`CssLineBoxCoordinates.ClosedInlineSpan`), including any
  whitespace it advanced over: `<span> </span>` covers the space, as in Chrome.

Only a span that draws something (`PaintsInlineDecorations`: border, background, outline, shadow) gets a rectangle; one with only padding
or margin is recorded so `LineContentEnd` counts its edges (a right-aligned line ending in a padded empty span no longer pushes it past the
edge), but stays rectangle-less, so empty anchors and the like are untouched.

**Also fixed, because the use case needs it.** A line holding nothing but an empty inline with a margin, padding or border is no longer
zero-height: CSS 2.1 §9.4.2 exempts exactly such lines. `GrowLineForEmptyInlines` takes `keepsALine` at the block-end hand-off and adds
the strut. Without it the "signature line" alone in a paragraph sat on a zero-height line, over whatever followed.

**Found by the review pass and fixed.** Several empty inlines alone on a right-aligned or centred line were each aligned as if alone,
so they overlapped: on a line with no word they are now aligned as one run from the first margin edge to the last (`StateEmptyInlineRectangles`).
A `margin-left` right after a word was read as a space before the box, so justification moved the box with the word after it: the span
now records its margin edge as its place. And an inline around the empty one did not reach over it, so its own background stopped short:
`ExtendInlineAncestors` widens each ancestor's rectangle on the line. Four of the five tests added for these fail on the first commit.

**Found by WPT and fixed.** The first commit lost five reftests while gaining five, so the painted rectangle was wrong in three ways:
- `CSS2/floats/float-in-inline-001`/`-002`: `FinalLineEdgesOf` takes a line's top from every rectangle on it, and the empty span's
  rectangle includes its vertical padding and border, so an absolutely positioned block beside it got a static position 60px too high. Empty
  inlines' rectangles are stated after alignment and are now left out there, as the method's own doc comment already implied.
- `CSS2/text/white-space-normal-007` and `css-text/line-break/line-break-anywhere-and-white-space-004`: a span ending its line kept the width
  of the collapsible spaces it held, which CSS Text 3 §4.1.3 removes there (`DrawnWidth`).
- `css-text/letter-spacing/letter-spacing-205`: a word's measure ends with the spacing after its last letter, and the span was placed after it.
  The spacing belongs between the two letters, outside the empty inline, so a span directly after a letter-spaced word now starts where the
  letter ends. On main neither half of that test painted the spans, which is why it passed there.

**Found by a second review and fixed.** The line-end whitespace rule first cut a span to its own edges (`DrawnWidth`), which threw away
an empty inline nested in it and left a gap after a sibling whose space was removed; the letter-spacing shift was decided span by span as
each closed, so with nesting (the inner one closes first) only the outer one moved. Both are now worked out once the line is built, per gap
between two words, over the tree of the empty inlines in it (`PlacedEmptyInlineSpans`): inside an empty inline there is nothing but
whitespace and other empty inlines, so the whitespace it holds is exactly what its walk width has besides its edges and its children. The
line's content end reads the same closed-up extents. Also: the wordless run is mirrored under rtl (the walk laid it out left to right, so
aligning it as one run had reversed its order), and `ExtendInlineAncestors` goes on past an enclosing inline with no rectangle on the line,
giving one that draws something a rectangle over the empty inline. Each has a test that fails on the commit before.

**Deliberately not done.** Under `::first-line`, the letter-spacing an empty inline is moved back by is the word's own, not the first line's.
- An empty inline held after a space whose next word wraps is drawn at the end of the earlier line, where its padding was reserved;
  so does Chrome, contrary to what this note first said (see [which line it is on](2026-12-22-an-empty-inline-is-on-one-line-and-vertical-columns-draw-it.md)).
- Vertical writing modes: the vertical flow (`CreateVerticalLineBoxes`) records no span, so nothing changes there.

**Evidence.** `EmptyInlineDecorationTests` (12, engine) and `EmptyInlinePaintTests` (2, public API, pixels); 9 of the layout tests and
both pixel tests fail with `StateEmptyInlineRectangles` disabled. Engine suite 21,011 passed before the §9.4.2 part.

**Found by the public-API coverage tests.** An empty inline right after a `<br>` at the end of a block was lost:
`DropATrailingForcedBreaksOwnLine` removed the last line because it held only the break, and the span recorded on it went with it. A line
holding an inline with a margin, padding or border is not zero-height (CSS 2.1 §9.4.2), so that line now stays when one of its empty
inlines has one (`AnEmptySpanAfterABreakAtTheEndOfABlock_KeepsItsLine`, 2 cases, both failed before).
