# Fixed table layout distributes column widths as CSS Tables says

- A declarative table's `RelativeColumn` weights now apply beside `FixedColumn`s; before, the relative columns split the leftover evenly.
- In `table-layout: fixed`, percentage columns that over-fill the table (with lengths, or alone adding to more than 100%) shrink in proportion instead of overflowing it.
- Extra width goes to `auto` columns, then length columns, then percentage columns; before, every column grew in proportion when none was `auto`.
- A percentage cell width now has the cell's padding and border added to it. A spanning cell's length width now covers the spacing between its columns.
- A `width: 0` first-row cell is a stated width (before, it was read as `auto`).
- A column that only a `colspan` reaches is kept in fixed layout instead of merged away.
- `width: min-content` on a table now applies (before, it behaved as `auto`).
