# Table effective columns

Found through `mathml/presentation-markup/scripts/munderover-align-accent-true`/`-false`: the references put a `th colspan="6"` over four columns
and expect the table as wide as the test's `colspan="4"`. wpt.fyi (2026-11-27): Chrome and Firefox pass both, Safari fails.

`TableGrid.ComputeColumnPlacements` now stops the column count (and each placement's `ColSpan`) at the last column a cell starts in, when there
are no `<col>`s. Capping the count alone did nothing measurable - the spanning cell still asked for the spacing of six columns and widened the
table by 4 px - so the width code reads the clamped span through `CssLayoutEngineTable.ColSpanOf` (ten call sites; the attribute-reading
`GetColSpan` stays for the placement algorithm itself, which needs the raw value to decide where a cell starts). An interior column no cell
starts in is not merged: only the trailing case is done.

Evidence: reftest floors css2-tables 178 and mathml 146, scripting css2-tables 189 and mathml 269; PeachBrackets (1481), Engine (20582) and
PeachPDF (2249) suites pass.
