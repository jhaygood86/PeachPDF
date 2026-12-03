# A spanning cell's declared width no longer overrides single-column widths (#2526)

`CalculateColumnWidths` (auto layout, no `<col>`) scanned rows in document order, so a heading
`colspan=2; width:100%` was split 50/50 first and a later 30%/70% row only won through `Math.Max`
(50%/70%): declared widths were lost. css-tables-3 §3.8.3 measures columns by increasing span, so
the scan now runs two passes: single-column cells first, then spanning cells, which give only the
shortfall (declared width minus what the spanned columns already state) to still-unset columns,
and add nothing when the columns already cover it.

Not done: the spec shares a spanning percentage in proportion to columns' max-content; that is not
known at this stage, so the shortfall is split equally (as the old code did).
Evidence: engine tests (20840) and PeachPDF.Tests pass; WPT css-tables 90 -> 91 (floor raised), css2-tables unchanged.
