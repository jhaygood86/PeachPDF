# An absolute box in a cell of a table split across pages is placed against the row's height

**Before:** in a table whose content split across pages, an absolutely positioned box inside a `position: relative` cell, placed with
`bottom` or a percentage `top`, was placed against the cell's content height, near the top of a cell its row had stretched.

**Now:** it is placed against the full height of the cell's row, as it already was when the table fitted on one page.

**Why:** CSS Tables 3 §4.2 makes the containing block of a cell's positioned descendants the area the cell was assigned (issue #2598).
