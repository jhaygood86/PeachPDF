# An absolute box in a table cell that continues in another column is placed against part of the cell

**Gap:** css-tables-3 §4.2 makes the containing block of a positioned table cell's absolutely positioned descendants the whole area the cell was
assigned. On pages that is what they are placed against, however many pages the cell crosses (#2626). In a multi-column container, a cell whose
row continues in the next column places them against its own box instead, which ends in the column its content does: a `bottom: 0` box is
drawn at the foot of the first column, or below it, and not at the cell's end in the last one.

**Why it was left:** the pages of a document are one below the other in one coordinate space, so a box is moved to a later page by its block-axis
position alone. The next column is beside the first, so the box has to move across too, by an amount that depends on which column each part of the
cell is in, and each column's geometry is captured separately as it is filled. `LayoutBodyRow` leaves columns out (`onThePageGrid`).

**Tracking issue:** not yet filed.
