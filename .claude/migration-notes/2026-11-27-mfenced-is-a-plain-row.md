# `<mfenced>` is a plain row

**Before:** `<mfenced>` was expanded into a row with synthesized fence and separator operators: `(`, `)` and `,` by default, or what its `open`, `close` and `separators` attributes said. Spoken text for the formula said the fences too.

**Now:** it lays out as a plain `mrow` of its children, with no fences and no separators, and the spoken text has none either. MathML Core dropped the element, Chromium never shipped it, and Firefox turned it off by default in version 73, so a document that relied on the fences already rendered without them there. The WPT test `mathml/relations/html5-tree/legacy-mfenced-element-001` expects exactly this.

Write the `<mo>` fences and separators out inside an `<mrow>` to keep them.
