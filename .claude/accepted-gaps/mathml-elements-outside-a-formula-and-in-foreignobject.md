# MathML elements made outside a `math`, formulas in SVG `foreignObject` and in iframes

- `force-horizontal-tb.html` (2 subtests; #2502) appends a MathML-namespace `unknown` element to a `div` and expects the user agent sheet's `* { writing-mode: horizontal-tb !important }` to apply to it. The box tree keeps no namespace for an element that is not in foreign content, so `math, math *` is the only form the UA rule can take.
- `integration-point-4.html` (2 subtests; #2503) reads the rectangles of a formula inside an SVG `foreignObject` under a `rotate(90) scale(2)`. The boxes of an SVG element are dropped once its scene graph is built (`CssBoxSvg.EnsureDocument`), so nothing inside a `foreignObject` has a rectangle for a script; the content is only painted, through `SvgForeignObjectContent`. Reporting them needs the foreignObject's matrix and a way to find a box that is no longer in the tree.
- `canvas-visited-privacy.html` (1 subtest; #2503) draws a standalone SVG image whose `foreignObject` holds HTML and MathML; the SVG builder makes nothing for a `foreignObject` outside an inline `svg` in an HTML document.
- `lengths-vi-vb-units.html` (2 subtests; Chrome passes 1; #2504) reads `iframe.contentWindow.innerWidth`/`innerHeight`, which the script host does not provide for a frame.
- `dynamic-childlist-002.html` (1 subtest, the `mtable` one; #2505): an `mtable` that holds `mspace` and absolutely positioned `mrow` children, built by appending, lays out differently from the same children built at once.

Tracking issues: #2502, #2503, #2504, #2505.
