# SVG text-anchor is inherited

Before: `text-anchor` applied only on the element that declared it. Centred or end-anchored text whose characters sit in a `<tspan>` (`<text text-anchor="middle" x="200"><tspan x="200">...</tspan></text>`, the shape most SVG editors write), or whose anchor is set on an ancestor `<g>`, was drawn start-anchored: it began at the anchor point instead of being centred on it or ending there.

Now: `text-anchor` inherits as SVG 2 section 11.10.1 defines, in inline and standalone SVG alike, so that text moves left by half (`middle`) or all (`end`) of its chunk's advance, which is where browsers draw it. A `<tspan>` with its own `text-anchor` keeps it, and `initial` resets to `start`, whether it is written as an attribute, in `style=""` or in a stylesheet.
