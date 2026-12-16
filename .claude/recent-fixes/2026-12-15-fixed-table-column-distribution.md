# Fixed table layout column distribution (#2590, #2398)

The issue was reported against the declarative builder, which left relative columns `auto` beside fixed ones because the engine
could not fit percentages there. The fix is the engine's (`CalculateFixedColumnWidths`, css-tables-3 §3.9.3); the builder now always
states percentages. No new property was needed.

Found by the WPT tables tests, which are mostly testharness and were not run: `css-tables` is now a module in
`testharness-modules.json` (floor in `wpt-floors-dom.json`). Chrome (156) was the oracle wherever the tests and the spec left room:

- A percentage cell's column is the percentage plus padding, and the whole is what shrinks. A spanning percentage gets no padding.
- `min-content` on a table is `width: 0`. Intrinsic keywords are parked for `GetBoxWidth` (`CssBox.CalcSizing`), which tables never
  go through, so `ResolveCalcSizes` rewrites it directly.

Not done: `max-content` and `fit-content` widths on tables are still read as `auto`. The auto layout algorithm is unchanged.
