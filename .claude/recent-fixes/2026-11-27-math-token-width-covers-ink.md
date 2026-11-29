# MathML token width covers the ink of its last glyph

`table-width-3` (a Mozilla test: a cell holds an italic `mi`, and the ink must not leave the cell). wpt.fyi on 2026-11-27: Firefox 161
passes, Chrome, Edge and Safari fail it, so it is a Gecko behavior to follow, not an expected failure. Blink sizes a token by the advance
and uses ink only for ascent and descent (`ComputeInkMetrics`, no rounding).

`MathLayoutEngine.TextInkRight` takes the last glyph's outline, adds the slant the canvases fake italic with when the font's
`SyntheticStyle` has it (`ObliqueSkewSinus` else `TextMeasurement.ItalicSkewAngleSinus`, tan of the shear times height), and the token is
`max(advance, that)` wide - in `PlainToken` and in each run of `TokenOfRuns` (the fallback path must do the same or a test and its
reference size differently: `mo-fallback-font` regressed until it did). `TextInk` also takes the ascent up to a whole pixel: the
remaining 13% tick on the cell border came from text being snapped when drawn, so ink started under the box top.

Not done: ink hanging to the *left* is not widened for. Evidence: reftest floor 144, scripting 264, PeachBrackets (1476), Engine (20582),
Scripting and the Math tests of PeachPDF all pass; `FormulaTokenInkTests` fails without the change.
