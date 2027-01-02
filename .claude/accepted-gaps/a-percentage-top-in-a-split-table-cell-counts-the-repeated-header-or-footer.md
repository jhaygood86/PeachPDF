# A percentage `top` in a table cell that continues on a later page counts the repeated header or footer

**Gap:** css-tables-3 §4.2 makes the containing block of a positioned table cell's absolutely positioned descendants the area the cell was
assigned. Where the table repeats its header or footer on each page, the room that group takes on the pages the cell continues on is counted
as part of the cell. A box placed by a percentage `top` is then up to that much lower than in Edge for each page before it, and a row's own `height` counts
the room too. In a row sliced below a repeated header, a percentage `top` that falls at the top of a later page puts the box behind the header, where it is
clipped. `bottom` follows the end of the row and is right.

**Why it was left:** a cell's height across pages is one distance in document space, from its top to the bottom of its row (#2626), and the repeated
groups lie within it. Leaving them out means mapping the percentage through each page's part of the cell and placing the box in the part it falls in,
where every other inset is resolved against a single height.

**Tracking issue:** #2650.
