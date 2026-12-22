# An empty inline is on one line when the next word wraps, and vertical columns draw it

Issues #2627 and #2628, the two gaps left by #2566
([empty inline border and background](2026-12-16-empty-inline-border-and-background.md)).

## Which line (#2627)

**The issue's premise was wrong, and so was the first version of this fix.** #2627 said Chrome draws an empty inline that follows a space on the
line of the next word when that word wraps. Measured in Edge 159 (Chromium), it does not: `A <e></e>B` keeps the empty inline at the end of the
first line, padding *and height*. It goes to the next line only with an inline that opens after the space and holds both it and the word
(`A <b><e></e>B</b>`): the line breaks before that inline. The same holds with a space after it, inline-blocks, right-to-left and vertical text.
Measure the browser before calling something a deviation. Firefox and Safari were not measured.

What was really wrong on main: the empty inline was split over two lines (drawn on the first, its height on the second), and in the wrapper case it
was drawn on the wrong one. An empty inline passed after a space is *held* for the next word (`PendingEmptyInlines`), since only that word says where the line
breaks. At the wrap, of a word or of an atomic inline:

- `LeaveHeldEmptyInlinesOnTheClosingLine` gives the closing line the ones it breaks after. Growing that line can push it over the page's foot, so
  it can take a break, and has to run before `OpenNextLine` and line-clamp. A space *inside* the wrapper (`A<b> <e></e>B</b>`) keeps them on the
  first line, which is why `HeldEmptyInline.Separator` records whose space it was.
- `MoveHeldEmptyInlinesToTheNewLine` moves the rest: their spans, their room, and the absolutely positioned boxes passed among them.
  `IsFirstChildOfItsParent` skips them, or the wrapper's start edge stays on the old line. The place is measured back from the
  cursor, which already includes cloned decorations (`box-decoration-break`).
- An empty inline on the last line of a page is passed again by the resumed flow. Its height was already guarded (`EmptyInlinesBeforeResume`), its padding was not.

Left as they were: an absolutely positioned box after or inside an empty inline that stays is placed on the first line with it (Chrome puts it on the second);
the space before an empty inline at a line's end keeps its width (Chrome removes it); a wrapper's own start padding stays on the
closed line when what wraps is an atomic inline, with or without an empty inline before it.

**Found by running it, not by reading:** a right-to-left line that *starts* with an empty inline was already wrong on main. The walk goes
left to right whatever the direction, so the room was to the left of the first word and stayed there after alignment, while the inline was
drawn past the block's right edge. `LeaveRoomForLeadingEmptyInlines` moves the content left by that room before bidi reordering. Beside a run of the other direction, two
empty inlines were drawn on top of each other, because the boundary place dropped its distance from the anchor word (`keepsItsDistance`).
Absolutely positioned boxes use the same function and keep the old answer: they take no room.

## Vertical columns (#2628)

`CreateVerticalLineBoxes` collects words first and has no cursor event for an empty inline. `VerticalInlineBoxEvents` now lists the empty
ones before each word, `NoteEmptyInlinesBefore` records them on the column with their distance to the words either side
(`CssLineBox.VerticalEmptyInlineSpans`), and `StateVerticalEmptyInlineRectangles` places them after alignment and reordering, from the word
they go with. At a wrap `TakeThoseLeftBefore` splits them by the same rule as the horizontal flow: the ones left behind end the closing column (`EndColumnWithEmptyInlines`), the rest stay part of the word's opening spacing.

- After a space they follow the word *after* them, since justification widens the space; otherwise the word before.
- `GetColumnContentExtent` counts the inline boxes' edges at the column's two ends (`VerticalLeadingRoom`/`VerticalTrailingRoom`), so
  `text-align` keeps that room. This also moves an end-aligned or centered column whose first or last word is in a padded inline.
- A box holding only empty inlines gets a column of its own when one of them has a margin, padding or border (CSS 2.1 §9.4.2).

## Evidence

`EmptyInlineWrapTests`, `VerticalEmptyInlineDecorationTests`, `EmptyInlineLineHeightTests` and the right-to-left cases in
`EmptyInlineDecorationTests` assert the rectangles, line heights and the words beside them after layout, for the shapes measured in Edge.
