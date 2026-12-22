# Table fixes: rowspan placement, repeated-header borders, cell-anchored boxes, cell alignment

Four changes to how tables render.

- **Cells after rowspans are in their own columns.** A cell in a row whose earlier columns are covered by rowspans that
  started in different rows, or a row below a colspan inside a rowspan of three or more, used to be placed one or
  more columns too far right, often outside the table. It is now in the column the HTML table-forming algorithm gives
  it, as in browsers.
- **A collapsed-border table with a repeating `<thead>` has its column lines on every page.** The body rows on every
  page but the last had no vertical borders, and a short stray piece of line was drawn in the bottom margin. Both pages
  are now boxed.
- **An absolutely positioned box in a `position: relative` table cell, placed by `bottom` or a percentage `top`, is
  placed against the full height of the cell's row.** It used to be placed against the cell's content height, near
  the top of the cell. This applies to a table that is not split across pages; a split table still places it the
  old way.
- **A middle- or bottom-aligned cell with a `line-height` smaller than the font's own aligns its text by its line
  box.** The text used to sit too high (by up to a quarter of the font size), and a `position: relative` offset on an
  inline element in the cell was partly or fully undone. Text under `line-height: normal` is unchanged.
