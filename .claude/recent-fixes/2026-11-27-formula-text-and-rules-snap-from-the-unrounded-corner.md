# Formula text and rules snap to whole pixels from the unrounded corner

`width-height-002`/`-003` (Chrome, Firefox and Safari pass; the references set the same text in a block): the formulas' glyphs and the radical's
rule were half a pixel off the references. A formula used to round its content corner to a whole unit (`FormulaFragments`' `Origin`), which put
the text up to half a pixel from where the same text sits in a block - HTML text is not rounded horizontally, only its baseline.

Now, with `SnapBoxDecorationsToCssPixels` on, the corner is left as laid out and `MathRenderer` puts each text origin on a whole pixel
(`SnapCoordinate`) and each rule's four edges on whole pixels. Traps hit on the way:

- Snapping the base `x` in the painter *and* the rule's edge afterwards compounds: the rule landed a pixel right of the glyph above it. Every
  snap is taken from the unsnapped base, in one place.
- The island of HTML a token holds is translated to the same pixel, or its edges (a red square under an `mspace`'s green) show a sliver.
- With snapping off the corner is still floored: `MathSourceParityTests` compares two parses' PDF content streams exactly, and an unrounded
  corner made them differ by float noise (16 failures until the floor was back for that mode).

Flake seen once, not reproduced in three reruns: one `PeachBrackets.Tests` failure in a run overlapping a WPT build. Evidence: MathML
scripting reftests 267, PeachBrackets (1481), Engine (20582), Scripting (299) and the PeachPDF math tests pass.
