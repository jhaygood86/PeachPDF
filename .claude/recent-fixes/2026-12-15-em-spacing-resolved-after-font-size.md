# `em` spacing and indent resolved once `font-size` is final (#2560)

`word-spacing`/`letter-spacing` (`html.valueComputation` "no-ems", run by the generated `CssPropertyRegistry`) and
`text-indent` ("text-indent", run by its generated setter) converted an `em` length to points the moment the declaration
was applied, through `StyleCarrier.NoEms`/`NoEmsTextIndent`. Declarations apply in cascade order, so when `font-size`
came later (later in the block, or from a rule applied after) `GetEmHeight()` still answered the parent's size.

`NoEms` and `NoEmsTextIndent` now return the text unchanged (kept, with their names, because the generator emits calls
to them and its golden tests pin those calls), and `StyleCarrier.ResolveDeclaredEmLengths` converts an `em` left in any
of the three once the cascade has settled, beside `ResolveDeclaredLineHeight` in `DomParser.FinishInheritedStyle` and
after an animated write (`AnimationApplier`, and `AnimationClock`'s registry writes).

**No flag, unlike `line-height`.** The first version set an `EmLengthDeclared` flag in `NoEms`, as
`ResolveLineHeightValueComputation` sets `LineHeightDeclared`, and every test failed: `ElementCascade` stores the style an
element computed *before* `FinishInheritedStyle` runs on the builder, and a box adopts that style with its `*Declared`
flags copied by name through a tuple (`DeclaredOf`, `DeclaredOfPseudo`, `AdoptSibling`). Threading a fourth flag through
all of them was unnecessary: an inherited value was made absolute at the parent, so an `em` found in the three values can
only have been declared on this box. The check reads the typed value (`LengthOrCalc` with `Length.Type == Em`) before any
string work, and `text-indent`'s string only when it contains "em".

**Not reproduced:** the report's 2.26mm baseline drop. On this branch's base it did not occur with the old code either,
in a plain layout or in the report's own markup through the PDF harness (bundled sans-serif, not real Arial), so it was
likely fixed after 0.10.1; the baseline tests stay as guards. `calc()` with `em` was never converted eagerly and is
unchanged.

**Evidence:** 7 of the 15 declaration-order tests fail on the old code (every case the report lists as wrong); 5,895
text/cascade/animation/SVG/declarative/pseudo-element tests pass.
