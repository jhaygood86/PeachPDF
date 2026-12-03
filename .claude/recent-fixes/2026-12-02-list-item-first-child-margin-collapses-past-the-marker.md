# `<li><p>…</p></li>`: the paragraph's top margin collapses through the item, past the marker

Tracker: [#2528](https://github.com/jhaygood86/PeachPDF/issues/2528). CSS 2.1 §8.3.1 (collapsing margins), §12.5.1 (list markers), CSS Lists 3 §3.

**Symptom.** The outside `::marker` was drawn one margin (1em) above the paragraph's first line; at a page break the paragraph could move on while the marker stayed behind.

**Cause.** The outside marker is `Boxes[0]` of its list item and is not out of flow, so `CssBox.FoldOwnAdjoiningBlockStartMargins` took it as the item's first in-flow child. It is inline, which ends the first-child margin chain, so the `<p>` margin stayed inside the item below the marker (which sits at the item's content top). `BlockContentListMarkerTests` fixtures all used `margin:0`, which hid it.

**Fix.** The chain walk skips `CssBox.IsOutsideMarker` boxes, the same predicate `GetPreviousSibling` and `LayoutBlockChildren` already use. The margin now offsets the item; marker and text share the first line.

**Not done.** The marker is still placed at the item's content top for block-level content (not against a descendant's line box); see the accepted gap `marker-box-layout.md` for why.

**Evidence.** New `BlockContentListMarkerTests` (margin collapses through; stays inside with a top border); engine and PeachPDF suites green.
