# Annotation islands and tokens whose HTML is only their text

`mathml/relations/text-and-math/non-mathml-children-in-annotation.tentative` (Chrome and Firefox pass). It needed three things, found in this order:

1. `annotation { display: initial }` has to draw the annotation: the user agent says `display: none` for it (`CssDefaults`), and an annotation with a display is
   an *island* like a token with HTML (`MathHtmlTokens.IsIsland`), a leaf of the formula built from `semantics`. The source node keeps annotations as children
   whatever their display (the speech reading of a `semantics` takes the `text/plain` one) - without that, `AccessibilitySvgMathTests` failed.
2. Kerning across the hyphen of `annotation-xml` ([the earlier fix](2026-11-27-kerning-across-a-break-opportunity.md)).
3. 2 pixels of anti-aliasing: the same string drawn as two words (`annotation-` and `xml`) rasterizes differently from one run, so the HTML's text is not
   drawn as HTML when it is only the token's own text (`MathHtmlContent.UniformText`: same font, color, no decoration, no box of its own around any of it).
   The token is then plain text, drawn by `MathRenderer` as the reference's `mtext` is. A compared `ActualLetterSpacing` of the token is `NaN` (measured lazily):
   compare the child's against 0.

Chromium sizes a token by the ink of its text, also one that holds HTML; Gecko sizes it by the box layout. They differ on `table-width-3`: Chrome fails it, Firefox
passes. The rule here: ink for inline-only content (`MathHtmlContent.InlineOnly`), the line's height for content with boxes of its own. The island is clipped to
its box, one pixel more to the right for inline-only text (the anti-aliasing of the last glyph), none for boxes: the clip is what keeps the overhang of an
italic `f` out of the cell in `table-width-3`.

Traps: the runner's shared WPT cache (`~/.peachbrackets-wpt`) was overwritten by a fetch from another checkout whose marker lacks `mathml/`; runs then report
`total 0`. Use `fetch --cache <own dir>` and `--wpt <dir>`. Evidence: MathML scripting reftests 270, plain 147; every module at its floor in both modes; the four suites pass.
