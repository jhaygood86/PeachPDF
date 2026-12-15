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
