# Empty inlines wrap with the word after them, and vertical columns draw them

Issues #2627 and #2628, the two gaps left by #2566
([empty inline border and background](2026-12-16-empty-inline-border-and-background-are-painted.md)).

## Wrapping (#2627)

An empty inline passed after a space is *held* for the next word (`CssLineBoxCoordinates.PendingEmptyInlines`): its height already went to
that word's line, but its inline-axis room had been added to the cursor of the line being filled, and its span was recorded there. Whether
the word wraps is only known when the word is reached, so the room cannot be withheld up front. Instead
`CssLayoutEngine.MoveHeldEmptyInlinesToTheNewLine` runs right after the wrap opens the new line, for a word and for an atomic inline
(`FitAtomicInlineOnLine`): it takes the held spans off the closed line, records them at the new line's start and moves the cursor past them.

- **Order at the new line's start.** An ancestor that opens after the space and holds both the empty inline and the word starts on the new
  line *before* the empty inline; `IsFirstChildOfItsParent` therefore skips the moved inlines, or the ancestor's start edge stays behind on
  the old line. An ancestor that *closes* between the inline and the word ends on the new line, and its end edge is part of the room moved.
- **Floats.** The shift below a crowding float has to count the moved room, not only the word.
- **A forced break is not a wrap**: at a `<br>` the inlines stay on the line it ends.
- The list of spans on the line before a page break (`EmptyInlineSpansBeforeResume`) is gone: a held span is no longer left on the closed
  line, so a resumed flow that passes the inline again is right to record it.

**Found by running it, not by reading:** a right-to-left line that *starts* with an empty inline was already wrong on main. The walk goes
left to right whatever the direction, so the room was to the left of the first word and stayed there after alignment, while the inline was
drawn past the block's right edge. Before this change that needed a paragraph starting with one; now every wrap can make such a line.
`LeaveRoomForLeadingEmptyInlines` moves the content left by that room before bidi reordering. Beside a run of the other direction, two
empty inlines were drawn on top of each other, because the boundary place dropped its distance from the anchor word (`keepsItsDistance`).
Absolutely positioned boxes use the same function and keep the old answer: they take no room.

## Vertical columns (#2628)

`CreateVerticalLineBoxes` collects words first and has no cursor event for an empty inline. `VerticalInlineBoxEvents` now lists the empty
ones before each word, `NoteEmptyInlinesBefore` records them on the column with their distance to the words either side
(`CssLineBox.VerticalEmptyInlineSpans`), and `StateVerticalEmptyInlineRectangles` places them after alignment and reordering, from the word
they go with. They wrap with the next word without extra work, because the room is part of that word's opening spacing.

- After a space they follow the word *after* them, since justification widens the space; otherwise the word before.
- `GetColumnContentExtent` counts the inline boxes' edges at the column's two ends (`VerticalLeadingRoom`/`VerticalTrailingRoom`), so
  `text-align` keeps that room. This also moves an end-aligned or centered column whose first or last word is in a padded inline.
- A box holding only empty inlines gets a column of its own when one of them has a margin, padding or border (CSS 2.1 §9.4.2).

## Evidence

`EmptyInlineWrapTests`, `VerticalEmptyInlineDecorationTests` and the right-to-left cases in `EmptyInlineDecorationTests` assert the
rectangles and the words beside them after layout.
