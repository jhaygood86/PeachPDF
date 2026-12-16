# A small table row without `break-inside: avoid` splits between its lines

[css-tables-3 §6.1](https://www.w3.org/TR/css-tables-3/#breaking-rules) says a user agent must attempt to keep a row
unfragmented when its cells span no later row and it is at most half the fragmentainer. The engine moves a row whose
cells *stopped* at the band foot only when the row or a cell avoids breaks (`AvoidedBreakCorrectionAppliesTo`, and
`FirstRowMovesTheTable` for the first body row), so wrapped text in a row that says nothing is cut between lines.
A row that overflows without stopping (a declared height) is moved either way.

Left out of the #2610 fix because honoring the size rule changes the pagination of every table with wrapped cells.
Tracked as [#2618](https://github.com/jhaygood86/PeachPDF/issues/2618).
