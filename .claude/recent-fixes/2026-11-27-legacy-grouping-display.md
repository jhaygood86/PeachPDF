# semantics/maction display rules, and why the sharing check had to learn about formulas

`mathml/presentation-markup/mrow/legacy-mrow-like-elements-002` (only Chrome passes). The spec's rules (fetched from the Editor's Draft, not remembered): the user agent sheet
has `semantics > :not(:first-child)` and `maction > :not(:first-child)` with `display: none` and nothing for `annotation`; my earlier `annotation { display: none }` was a shortcut
and is gone. The tree builder takes the children whose computed `display` is not `none` (`DisplayedChildren`; the formula read from source with no boxes shows its first child).
`display: math` had to become a parsed value (`Map.DisplayModes`, mapped to inline).

Traps:
- The rule is `math ...`-scoped: `non-mathml-namespace-001` creates HTML elements named `semantics` and `maction`, which must keep both children.
- A `:first-child` rule in the user agent sheet switches sibling style sharing off for *every* element of every document (two engine tests guard it, and that is what they caught).
  `RuleSharing.MathScoped` (selector starts with `math `) makes such a rule no rule for an element that is not in a formula, as the quirks-only rules are no rule outside quirks mode.
- The annotation text in the legacy test is `<span>` in a non-integration annotation: the HTML parser breaks out of the formula for it, so the annotation holds only white space, which
  the island's text now collapses (it was drawn as a missing-glyph box). `CorrectMathTokenContent` also runs for a displayed annotation whose children are not HTML.
Evidence: MathML scripting reftests 272; suites pass; every module at its floor (see the commit).
