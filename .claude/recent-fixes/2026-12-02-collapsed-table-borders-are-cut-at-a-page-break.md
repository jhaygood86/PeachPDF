# Collapsed table borders are cut at a page break (#2525)

A `border-collapse: collapse` table that ran onto a second page drew each vertical line as one segment from the
first row to the last, across the gap the break leaves, and drew the line between the last row of a page and the
first of the next only once, under the row above it, so the continued row had no top border.

`CssLayoutEngineTable.CutCollapsedBordersAtRowBreaks` runs after the segments are emitted. It finds each break from
the final row geometry (consecutive body rows whose far/near edges are more than 0.5 apart; collapsed rows are
flush otherwise), cuts every vertical segment at the gap, and repeats the horizontal segment centred on the end of a
page above the row that continues. Deriving the gaps from geometry rather than from `PageBreakBottoms` is what makes
it hold for every pass and relocation. A table with a repeating `<thead>` does not get the repeated line: the
header's own boundary segment, emitted per page by `EmitHeaderFooterBorderSegments`, is that line. Vertical
(`writing-mode`) tables have their own column-break cut and are skipped.

Found by running it: the WPT runner had no print mode, so `collapsed-border-fragmentation-001/002-print` were laid
out as screen pages and failed for a reason that had nothing to do with borders. The runner now lays a
`flags=paged` test out as print pages (5in x 3in default) and compares the `reftest-pages` pages with every page of
the reference; both tests pass and the `css-tables` floor was raised.

Not reproduced: a first row of one cell spanning every column does not lose the vertical lines below it in a single
page table (`ASpanningFirstRow_DoesNotRemoveTheVerticalLineBelowIt`).
