# An element keeps its own attributes when its children change; an intrinsic measure unpins grid items

Last two of the in-place update differences found by trusting the updated boxes over a rebuild:

- **The element's own attributes were skipped when its children changed.** An attribute change inside a block whose contents were made again is already in what was made, so it was left out of the restyle, and `block.Contains(element)` is true for the block itself: a script that set `style.position = 'relative'` on a table cell and appended an absolutely positioned child to it left the cell's own box unstyled (`abspos-container-change-dynamic-001`; the child sat in the wrong containing block, for layout reads too). Only elements strictly inside a made-again block are skipped.
- **A grid's intrinsic measure read a pinned item size.** A grid item's content size is pinned to what its layout gave it (`ItemContentCommit`) and put back when the grid lays out again, but `MeasureIntrinsicWidth` runs before that, from an enclosing grid's track sizing: the nested grid's items counted as explicitly sized at the earlier answer (`grid-relayout-with-nested-grid`: 184 px against 100). It unpins the items first, as the layout does.

`AnElementWhoseStyleAndChildrenChangedTogether_ReadsAsAFreshLoadDoes` and `ANestedGridLaidOutAgainAfterABlockIsAddedBesideIt_ReadsAsAFreshLoadDoes` read the geometry and compare it with a fresh load of the changed markup (the first fails without its fix). All 22 scripting reftests that regressed when the updated boxes were trusted over a rebuild now pass.
