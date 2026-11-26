# mtable: columnspan and rowspan, no spacing between cells, element boxes on whole pixels

`mtd` honors `columnspan` and `rowspan` (`rowspan="0"` is to the end of the table): the table is a grid, and a cell that spans several rows or columns is centered
over them. The cells of an `mtable` are no longer set apart by a default gap (MathML Core has none; the padding of an `mtd` is what holds them apart). The background
and border of a MathML element are painted on whole CSS pixels, so neighbors meet without a faint seam.
