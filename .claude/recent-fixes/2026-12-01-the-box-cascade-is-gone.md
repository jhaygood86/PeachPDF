# The box cascade is gone: a box takes its style from its DOM node, a text or anonymous box inherits

**Landed on `feat/box-cascade-removal` (from `feat/dom-tree` at b253fef89, nothing pushed).** Plan stage 5. What is left of the box as a selector node (`ICssDomNode` on `CssBox`) is listed at the end.

## What is where now

- `DomParser.CascadeApplyStylesAlongPath` has two branches. A box `ElementCascade.CanStyle` accepts (an element's box, or a pseudo-element's box with a `PseudoSource`) adopts the style of its element or virtual child
  (`AdoptElementStyle` / `AdoptPseudoElementStyle`) and runs `FinishStyle` on itself. Every other box (text, anonymous, the root, a box of a document the cascade is not run over) does `StartStyle` + `FinishStyle` and nothing
  else: it inherits from its parent box, and the result is cached by (own style, parent style) in `CssValueParser.InheritedOnlyStyles`, which is now the only cache of the cascade. No rule or attribute reaches such a box.
- `CascadeApplyStyles` (the entry for a box cascaded on its own: a restyle, a text edit, a marker, a first-letter box) always makes an `ElementCascade`, also for a box that is no element's (the root of the boxes): the
  elements under it are styled from the DOM as at load. `UseElementCascade`, `ElementCascadeByDefault` and `PEACH_ELEMENT_CASCADE` no longer exist; `RecascadeForState` lost its `onElements` argument.
- **Animation.** `AnimationApplier.Apply` was already generic over `StyleCarrier`, so a snapshot (`AnimationProgress`) needed only `CanStyle` to stop declining it. A running clock keeps its values by box in `_byBox` and
  now finds them for a style made with no box too (`AnimationClock.StateOf`: a `StyleBuilder`'s source element, or pseudo-element, against the states' own `Element` / `PseudoSource`), so `ApplyLiveValues` works when the
  recascade of an animated subtree (`PrepareLayout`) runs on elements. `CssValueInterpolator.TryMixTransformMatrices` used to answer "flip" for a style that was no `CssBox` (it wanted the laid-out size for a
  percentage); the percentage cases are refused by `DependsOnLayout` anyway, so `ComposeTransformFunctions`/`BuildFunctionMatrix` take a `StyleCarrier` and the eight mismatched-transform-list snapshot tests pass again.
- **Footnotes.** `::footnote-call` and `::footnote-marker` boxes get a `PseudoSource` on the footnote body's element (`DetachOneFootnoteBody`), so the element cascade styles them; the call inherits from the box it is
  put in, the marker from the body.
- **Markers of pseudo-elements.** `::before { display: list-item }` gets a marker box whose originating thing is a pseudo-element, not an element. `PseudoElement` gained `Via` (the pseudo-element it hangs on) and
  `Nested`/`AddNested`; the selector engine matches the rest of a compound against `Via ?? Originating` and walks up from there, and `ElementCascade.StyleOfNestedPseudo` makes the style (inheriting from the style of
  the pseudo-element it hangs on). A `p::marker` or `*::marker` rule does not reach it, a bare `::marker` and `body ::marker` do, as for the box before (`NestedPseudoElementTests`).
- **TeX.** `TexMathRewriter.Rewrite(CssBox, ...)` (which made `math` boxes whose tags had no DOM node) is gone. The DOM version (`Rewrite(Document)`, already used for a scripted page) runs in `GenerateCssTree` on the
  parsed document before the layout tree is built from it, so every formula element is an `Element`. The retained markup document is rewritten once (the text with `$..$` in it is gone afterwards, the rewrite is idempotent).
- **Boxes with no element are matched as a node of no name.** `AnonymousBoxNode` (`Html/Core/Dom/`) stands for a box with no element for the three things that still match rules for one: the `::first-line` of an anonymous
  block (a bare `::first-line` rule), a highlight (`::selection`) resolved for the root of the boxes, and `TreeScopeOf`. `ResolveFirstLineInlineStyle` matches an inline box's own rules through its element or
  pseudo-element. `CssData.CompareStatefulMatches` (the restyle's "do the rules this box matches differ between the two states") now asks the element or pseudo-element of the box, with a `PseudoMatchSink.Box` for
  "would this match add a ::before box"; nothing asks a `CssBox` for its rules any more in production.

## What was deleted

About 2,000 lines net (`git diff --shortstat` of the stage: engine and tests): the box path of `CascadeApplyStylesAlongPath` (the sibling-style sharing, `MatchedPropertiesCache` and its file, `ApplyDeclarations` on a box, the
verification hooks `VerifySharedStyles`/`SharedStyleCheck`/`VerifyBuilderCascade`/`StylesEquivalent`, the `ancestors` Bloom filter parameter), `DomParser.AddShadowRules` (the box overload),
`CssData.CanShareStyleAmongSiblings` + `SelectorSiblingStability` (and the `Stable`/`BoxCreatingSubjects`/`MathScoped` halves of `RuleSharing`), `AncestorBloomFilter` with `BeginAncestorMask` and the mask of every
`RuleData` (the mask was all ones since the box cascade stopped feeding it), `CssBox.PseudoMatch`, `TakePseudoElements`, the box branch of `CssData.GatherMatchedRules` and the "make a box when a box matches
`::before`" side effect, `ElementCascade.Verify`/`VerifyPseudoElements` and the `PseudoCascadedStyles`/`PseudoInheritFrom` the box cascade fed them, the `matched.*` tags of the `css.cascade` span, the matched-properties variant
of the benchmarks. Tests that existed only to compare the two cascades or to check the caches went with them (`ElementCascadeTests`, `XhtmlElementCascadeTests`, `MatchedPropertiesCacheTests`,
`SiblingStyleSharingTests`, `StyleBuilderCascadeTests`, `SelectorSiblingStabilityTests`, the Bloom filter half of `IdentHashAndBloomFilterTests`, the oracle halves of `ElementCascadePseudoTests`).

## Kept on purpose

`StateDelta`, `AdoptStyleDelta`, `CascadeResult` and `InheritedOnlyStyles` (as the brief says). `CssBox : ICssDomNode` (see below).

## Found by running it

- **A box cascade that is cheap on the stack finds deep documents later.** `DocumentDepthLimitTests.ADocumentTooDeepForTheStack...` (300 nested divs on a 512 KB stack) used to throw `HtmlRenderException` from the
  `StackGuard` in the (very large) frame of the box cascade. With that frame gone the walk is deep enough to get to `CorrectTextBoxes` and, in a chain `ActualFont -> GetEmHeight -> ActualFont`, up the whole document
  when the first text box asks for a font that is not made yet: a real stack overflow (test host crash, exit -1073741571). `CorrectTextBoxes` and `DerivedStyle.GetEmHeight` now call `StackGuard.Ensure`.
- **`QuirksExcludesInteractionOnlyCompound` knew only boxes.** In quirks mode a bare `:hover`/`:active` (or a compound of them) matches only links; the compound matcher implemented that for a `CssBox` and not for an
  `Element`, which the old restyle hid (the box comparison of the two states said "same", so the element cascade was never asked). With the comparison on elements the test
  `ABareHoverMatchesOnlyLinksInQuirksMode(":hover:active")` moved a div by 67.5 pt. The element branch is the same test as `DoesRuleSelectorMatch`'s. This is a fix of a latent defect in the element cascade, not new behavior of the page as loaded.
- `GenerateCssTree` rewrote TeX on boxes after the build; the test that asserted the tree shape after `Rewrite(root, ...)` now asserts it on the DOM.

## Evidence

- Box-dump corpus (`BoxStyleCorpusTests.DumpTheCorpus` over the 256 showcases exported by the harness's `--html-only`): the 256 hashes are equal to the ones the build before the stage wrote, in default mode and with
  `PEACH_ELEMENT_CASCADE=0` (the box cascade), after every step that could change them. The corpus has no animation, no live clock and no restyle, which the suites cover.
- Debug net10.0: `PeachBrackets.Tests` 2155, `PeachBrackets.Engine.Tests` 20721 (21138 before: the deleted oracle and cache tests), `PeachBrackets.Scripting.Tests` 754, `PeachPDF.Tests` 2275 (9 skipped), all passing.
- A probe in `CascadeApplyStylesAlongPath` (not committed) counted the reasons a box still went the box way across the four suites before each deletion: text/anonymous (59k), a running animation (5k), the root of the
  boxes as the entry of a cascade (1k), footnote boxes, TeX formula boxes (781), the marker of a `::before`, and the oracle tests' own `UseElementCascade = false`. Each is the step above; none is left.
- Showcase PDF hashes (Release) and the WPT floors are not run here.

## Not done, and why

- **`ICssDomNode` on `CssBox`, `CssData`'s `node is CssBox` branches and `CssBox.SelectorChildren`.** Nothing asks a box for its rules now, but a box is still a node *above* other nodes: `SvgCssBoxDomNode.Parent`
  (an inline `<svg>`'s elements match rules whose ancestors are the page's boxes), `MathSourceElement.Parent` (a formula's markup, held as source elements and not boxes, has the `<math>` box as its parent),
  `ElementQuery` (the box walk, `UseBoxWalk`), `SelectorChildrenView`, `CssBox.SiblingPosition`, `CssVarResolver`, `ShadowStyleMatching` and the SVG selector walk of `InteractionRestyler` take a `CssBox` as a node. Moving them to the DOM's own nodes is the SVG/MathML stage of the plan (S2-S4) and
  not a deletion; removing the interface from `CssBox` fails to compile in about 25 places in those files (tried and put back).
- The animation clock is still keyed per box (`_byBox`, retained layers, tracks); only the *lookup of live values* goes by element. Re-keying the retained layers and transitions by element (one element, several boxes
  when an inline is split) was not needed to take the document off the box cascade and is a separate change.
- `StartingStyles`/`WithStartingStyle` and `CssData.SiblingRulesMayReach` stay: they are about the element cascade's restyles, not the box cascade.
