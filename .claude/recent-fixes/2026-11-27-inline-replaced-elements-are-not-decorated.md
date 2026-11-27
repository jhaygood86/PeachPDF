# An inline replaced element is an atomic inline, so a decoration skips it

`DecorationContent.Collect` returned early for every replaced box (`MonolithicContent.IsReplaced`) before it asked whether the box
was an atomic inline. The early return meant an inline `<svg>`, `<img>` or `<math>` was never recorded as an exclusion, so the
underline of a link that held one was drawn across it (CSS Text Decoration 3, section 2.4: atomic inlines are not decorated).

The atomic-inline check now comes first; a replaced box that is not inline (blockified as a flex or grid item) still returns
without contributing. Found by `mathml/relations/html5-tree/integration-point-2` (a blue 3 px line across a green square), which
is also what raised the reftest floor to 143 and the scripting floor to 263. `FormulaDecorationTests` covers the formula and
`<svg>` cases by pixel.
