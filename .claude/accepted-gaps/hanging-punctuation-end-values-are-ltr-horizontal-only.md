# The end values of `hanging-punctuation` are left-to-right horizontal only

`force-end` and `allow-end` (a stop or comma ending a line) and `last` (a closing bracket or quote ending the block) are left out of the fit test in `FlowBox`, and `force-end`/`last` are applied at line close by `ApplyEndHang`, which stores the hung advance in `CssRect.HungEndWidth`; `CssLayoutEngine.LineContentEnd` subtracts it so right/centre alignment and justification let the character overhang.

Right-to-left lines and vertical writing modes are skipped (CSS Text 3 §8.1 has no such limit); the end edge there is the physical left (or bottom) edge and `ApplyEndHang` returns early.

A border or padding closing the inline after the character blocks hanging, as the spec requires. Tracked in #2145.
