# Anonymous boxes for the HTML a formula token holds

`mathml/presentation-markup/operators/mo-single-char-and-children`. Two causes:

- `<mo>X<span></span></mo>` had width 0 (probe: bounds `Width=0`, no ink). A token's HTML children are blockified, so the text beside the span is inline content
  next to a block, and the box pipeline expects an anonymous block around it; the passes that make them (`CorrectInlineBoxesParent`, `CorrectBlockInsideInline`...) are
  skipped inside `<math>`. `DomParser.CorrectMathTokenContent` runs the same list `CorrectForeignObjectContent` runs, with the token (or an `annotation`) as the root
  of each run, for tokens that hold a non-foreign element. The two engine tests that asserted the box tree of `<mtext>a<b>bold</b>c</mtext>` now see the text in
  anonymous blocks, which is the structure the layout needs.
- `MathOperators.PropertiesOf` looked the dictionary up by the token's text even when the token held elements. With elements the default properties apply.

The reference of this test renders the plain `X` rows with gaps like the others, and the test used to match them *by accident* in the two mixed rows (both invisible):
a reftest where both sides lose the same content passes. Evidence: MathML scripting reftests 271; plain 147; all modules at their floors in both modes; suites pass.
