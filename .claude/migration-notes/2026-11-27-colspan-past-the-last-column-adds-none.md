# A colspan past the last column any cell starts in no longer adds a column

A cell with `colspan="6"` in a table whose other rows have four cells used to make the table six columns wide: two empty columns that took
border spacing (4 px with the default spacing) and, for the spanning cell, the spacing of the columns it reached over. Blink and Gecko count
only the columns a cell starts in (their "effective columns"), so the table was four columns wide there; it now is here too. A table with
`<col>` elements keeps the count the `<col>`s declare.
