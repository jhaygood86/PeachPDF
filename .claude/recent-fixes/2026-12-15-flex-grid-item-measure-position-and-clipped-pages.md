# Flex/grid items measured at the container top (#2556, #2552); clipped overflow makes no page (#2567)

**#2556 and #2552 had one cause.** The flex engine measures an item by setting its `Location` to the container's content
top and calling `CssBox.PerformLayout`, which hands the item to its frame (`LayoutBlockChild` with `framePlacesChild:
true`). The frame is the flex container, and `ResolveBlockChildOffset` placed the item the way a block frame places any
child: below its previous in-flow sibling. Found by logging `Location` around each measuring layout and catching the
setter's stack: item two went from 425.20 to 630.92, the bottom of item one. A table in item two was then measured
against a page foot it never reaches, split there, and the line's cross size (read live off the item's box) carried the
split. Grid measures the same way and had the same defect. `ResolveBlockChildOffset` now ignores the previous sibling
for a flex or grid item (`IsFlexOrGridItem`), so every item is measured at the container top, as the engine meant.
#2552's overlap went away with it: with the measurement right, the split grows the container by the page-foot space.
`LayoutContentAtItsAssignedPosition` (the commit pass's entry) was considered and not used, because it also skips the
inline-size resolution the measuring pass relies on.

`GridTallerThanPage_PaginatesWithoutError` had passed only through this bug: its 20 rows of 40pt fit one page, and it
saw a height over 842pt because the measuring pass stacked all 40 items. It now has 30 rows, which really are taller.

**#2567.** `FragmentEmitter.IsPrintableContentIn` decides whether a slot holds anything worth a page, and counted a
box's rectangles in the band with no regard for an ancestor's overflow clip, so content past the bottom of a page-sized
`overflow: hidden` sheet added a blank page. `OverflowClipBandOf` intersects the box with the clip of every ancestor on
its *clipping* containing-block chain (`DomUtils.ClippingContainingBlockOf`, the chain paint and `OverflowClipOf` walk)
that has a definite height, using the clip paint draws (`RenderUtils.OverflowClipGeometryOf`). A first version walked
`GetNearestPositionedAncestor` and took each clipping ancestor's padding box; the review pass found three ways that
disagreed with paint, each now a test that failed on it: `overflow-x: clip` (block axis visible) dropped pages holding
visible content, content inside an `overflow-clip-margin` was counted as cut, and an abspos box in a non-positioned
*transformed* clipping sheet escaped the clip. An auto-height ancestor is left out: its bottom
can be provisional while it continues, and content does not overflow it in the block direction. A rectangle the clip
cuts exactly at the band's top does not count, or a sheet ending where its page does would still make the next page.
Applied only to live boxes, not captured instances (`snapshot` non-null), whose geometry is their own.

**Evidence:** the #2556 tests (flex at 140 and 150mm, grid at 140mm) reproduce the reported 92.35mm and fail without
the fix; the four #2552 cases (flex and grid, tall item first or second) fail without it; four of the six original #2567 page
counts fail on the old emitter, and the two guard cases (visible overflow, containing block outside the sheet) pass
either way. 2,643 flex/grid/fragmentation/page/break tests pass.

## After the maintainer's review

**Whole pages lost under a tall clipping box.** `OverflowClipBandOf` read the ancestor's live `Bounds`, but a box that continues onto
a later page has no height applied while its earlier slots are frozen: the band ran from its top to its top, and every page it was on
came out empty or was not made (`overflow: clip`, `overflow-y: clip`, `contain: paint`, an `aspect-ratio` box, an
`overflow-clip-margin`). The band now uses the larger of the live height and `ResolveDefiniteHeightValue` (fragmentation only ever adds
to the live one), and leaves out an ancestor whose height is still nothing, which keeps content rather than cutting it. `overflow:
hidden` happened to survive in the first fixtures. The new tests use a clipping box three pages tall.

**Items in a column measured at the container's top.** Skipping the previous sibling is right only for items that can share a row.
`CssBox.StacksItsItems` now keeps it for a column flex container and for a grid with at most one column track, no template areas and
row auto-placement (a vertical writing mode is left as it was). Without it a split inside a later table was not counted in that item's
height, and the totals after it were drawn over the repeated header. The fixture that reproduces it needs the table to split near the
top of the next page: 20pt rows reproduce it, 30pt rows do not. With the change the positions match `main` exactly.

**Evidence:** eight clipping-box cases (five failed before) and four stacking cases (all failed before); 3,916
flex/grid/fragmentation/overflow/clip/page/break/table tests pass.

**Later rows (from the review pass).** The first version of `StacksItsItems` made every item of a multi-column grid or a wrapping
row flex container skip its previous sibling, so items past the first row were measured at the container's top: a regression from
`main`, where they were measured below the item before them. `CssBox.ItemAbove` replaces it: null only for an item in the first row
(every item of a row flex container that does not wrap, the first N of a grid with N column tracks); the item N before it in such a
grid; the previous item everywhere the rows are only known after layout (a wrapping flex container, template areas, a repeated or
column-flowing track list, a vertical writing mode), as on `main`. Three placements that failed with the first version pass. A sweep of
102 placements left two failing (a table that moves whole to the next page), and both fail on `main` too.

**A clipping table cell.** A cell's declared height is a minimum (CSS 2.1 §17.5.3), so `OverflowClipBandOf` no longer takes it as the
band's height. The case the review described (a clipping cell three pages tall) kept its pages before this too, so the test guards it
but did not fail first.
