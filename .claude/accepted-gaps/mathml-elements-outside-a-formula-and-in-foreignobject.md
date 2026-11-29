# MathML elements made outside a `math`, and formulas in SVG `foreignObject`

- `force-horizontal-tb.html` (2 subtests) appends a MathML-namespace `unknown` element to a `div` and expects the user agent sheet's `* { writing-mode: horizontal-tb !important }` to apply to it. The box tree keeps no namespace for an element that is not in foreign content, so `math, math *` is the only form the UA rule can take.
- `integration-point-4.html` (2 subtests) lays out a formula inside an SVG `foreignObject`; the formula reports no size there.
- `dynamic-childlist-002.html` (2 subtests) appends and removes children of `mspace` and `mtable` and compares the layout with a reference built the same way; `mtable` differs in its vertical position and `mspace` in whether a child is displayed.
- `lengths-vi-vb-units.html` (2 subtests; Chrome passes 1): `vi` and `vb` give 0, the test expects the writing-mode dependent viewport lengths.
- `canvas-visited-privacy.html` (1 subtest): a MathML `a` in an SVG drawn to a canvas must come out with the `:any-link` colors of an unvisited link.

Tracking issue: not yet filed.
