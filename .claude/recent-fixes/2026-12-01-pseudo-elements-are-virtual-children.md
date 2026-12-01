# Pseudo-elements are virtual children of their element, and the element cascade styles them

**Landed on `feat/pseudo-virtual` (from `feat/dom-tree` at 9a500a1fc, nothing pushed).** Plan stage 3, P0 to P3. P4 (footnote call and marker) is not done.

## What is where now

- **`PeachBrackets.Dom.PseudoElement`** (`Dom/PseudoElement.cs`, internal, not a `Node`). Owned by its originating `Element` in `Element.PseudoElements` (made by the match of the element's rules, once per name, in the order found; replaces
  the write-only `MatchedPseudoElements`). It is never in `ChildNodes`, `Children`, a query, a mutation record or a serialization (a test asserts it). It holds `Name`, `Originating`, the `ComputedStyle` the element cascade made for it
  (`CascadedStyle`, step 9 like an element's), its `StyleBuilder`, and the stateful-candidate flags. It is an `ICssDomNode` (`TagName` null, no attributes, no children, `Parent` = the originating element), which is all the selector engine
  needs: `DoesSelectorMatch(CompoundSelector)` matches the rest of a subject against `Originating` and the name against its own, and the two chain matchers advance to `Originating` after the subject, as they did to `pseudo.ParentBox`.
- **`ElementCascade.StyleOfPseudo(element, name, inheritFrom)`** (`ElementCascade.Pseudo.cs`) makes the style on a `StyleBuilder` through the same `StartStyle`/`ApplyDeclarations` an element goes through, inheriting from the originating
  element's builder, or from `inheritFrom` (the box's structural parent: a `::first-letter` split off a descendant's text). `StyleOfPseudoSubject` is the same for the pseudo-elements that never have a box (`::first-line`,
  `::selection`, `::highlight()`), whose rules are gathered by `GetFirstLineStyleRules`/`GetSelectionStyleRules` (now taking any `ICssDomNode`) and applied by `DomParser.ApplyPseudoSubjectDeclarations` (shared with the box path that is kept).
- **Boxes keep every flag and gain `CssBox.PseudoSource`** (rare state). `CssData.CreatePseudoElementBox` sets it (`AdoptElementStyle` passes the virtual child; the order is unchanged: marker and `::before` at index 0, `::after` appended), as do
  `EnsureListItemMarkers`, `SplitFirstLetter` and `ResolvePlaceholderStyle`. `ElementCascade.CanStyle` accepts a pseudo-element box that has one, `CascadeApplyStylesAlongPath` calls `AdoptPseudoElementStyle` for it (adopts the style, the
  logical-property state, the declared flags, the stateful flags, records it) and then `FinishStyle` runs on the box as for an element's box. The box cascade is skipped for it. Content (counters, quotes, `attr()`, `string()`, footnote
  numbers) still resolves on the box (`CssContentEngine`): the virtual child carries style only.
- **Kinds on the element cascade now:** `::before`, `::after`, `::marker` (rule-matched and `display: list-item` ones), `::first-letter`, `::placeholder`, `::first-line` (`ResolvedFirstLineStyle`), `::selection` and `::highlight()`
  (`ResolveHighlightStyle`). The detached carrier box the layout and the painter read a style off still exists for the last three (they read `CssBox` members and `style.ParentBox`); it only adopts the virtual child's style now, where it used
  to be cascaded into.
- **Kinds still on the box cascade, on purpose:** `::footnote-call`/`::footnote-marker` (P4: last tree pass, `FootnoteSourceBox`); `FirstLineInlineStyle` (it is the element's *own* cascade run over its box-tree parent's first-line style, not a
  pseudo-element's style: the parent can be an anonymous wrapper, which has no element); a `::first-line` of a box with no element (a bare `::first-line` rule reaches anonymous blocks); every pseudo-element in a document the element cascade
  declines (animation running, host attribute overrides, a text edit's `RecascadeSubtree`).

## Found by running it

- **A pseudo-element reads attributes of the element it belongs to** (`attr()` with a type, `CssVarResolver.TryReadTypedAttribute`, `box.OriginatingElement`): the virtual child's node view has to say so (`TypedAttrTests` caught it, the
  first and only failure of the switch).
- **The pseudo-element's box is not where the rule matched for `::first-letter`**: `div::first-letter` splits the letter off a `span` inside the div, the box is a child of the span, and the box cascade recorded its style under the span. The
  virtual child belongs to the div and inherits from the span (`Element.PseudoInheritFrom`, set where the box cascade records the style, for the check).
- **Existing box-cascade behaviour copied on purpose, not fixed (changes output):** a pseudo-element box has no `TreeScope`, so a shadow tree's own style sheet never reaches a `::before`/`::after` in it
  (`<x-card><template shadowrootmode=open><style>span::after{content:'inner'}</style><span>`: the box cascade leaves `content: normal`). `ShadowStyleMatching.TreeScopeOf(PseudoElement)` answers null for the same result; answering the
  originating element's scope is the whole fix, and would change the output of such a page.
- **Existing box-cascade crash, not touched:** with `PEACH_ELEMENT_CASCADE=0`, `:host::before` and `::slotted(i)::before` rules in a shadow tree (and `::part()::before` from outside) throw `Collection was modified` from the box walk: matching the
  rule for a host or slot creates the `::before` box while its children are being walked. The element cascade does not (the names go to the element, the boxes are made after). Fixture: `ElementCascadePseudoTests` page "shadow trees and containers" before it was trimmed.
- A first-letter box's ancestors in a complex selector: the box cascade lets the *structural parent* stand for the originating element when walking `div p::first-letter` upward (one level too many for a letter split off a nested inline);
  the virtual child walks from the originating element. No showcase and no hand page showed the difference, so it is not pinned either way.

## Evidence

- `ElementCascadePseudoTests` (new): nine hand pages compared with `ElementCascade.Verify` (strings, `attr()`, counters, quotes, `none`/`normal`/`url()`, list markers, first-letter/line, placeholder, selection/highlight, combinators, `:not()`,
  `*::after`, `:hover`/`:link`/`:empty`/`:nth-child`, shadow trees, container queries, `var()` and `inherit`); three pages whose boxless pseudo-element styles are dumped under both cascades (`UseElementCascade` true and false) and compared;
  a structural test (every generated box has its `PseudoSource` and the virtual child is in no tree or query); `CompareTheCorpus` (`PEACH_STYLE_CORPUS`, `PEACH_STYLE_PSEUDO`) over the 256 showcases: 750 pseudo-element boxes, 0 differences.
- `BoxStyleCorpusTests.Dump` now also writes `::first-line`, `::first-line (inline)`, `::placeholder`, and the resolved `::selection`/`::highlight(mark)` styles of each box. The 256 hashes with the element cascade (the default) equal the
  ones with `PEACH_ELEMENT_CASCADE=0` (the box cascade, the oracle) after every step.
- Debug net10.0: `PeachBrackets.Tests` 2150, `PeachBrackets.Engine.Tests` 21008, `PeachBrackets.Scripting.Tests` 754, `PeachPDF.Tests` 2275 (9 skipped), with and without `PEACH_ELEMENT_CASCADE=0` for the first two.
  Showcase PDF hashes (Release) and WPT floors are not run here.

## Risks for the Release gates

- The highlight styles are resolved when a painter first asks, through a throwaway `ElementCascade` seeded from the boxes above the element (`HighlightOnElement`): one per element per highlight name, cached on the box as before. A page that
  selects text across thousands of distinct elements pays a seeding pass per element.
- `GetFirstLineStyleRules`/`GetSelectionStyleRules` called with an `Element` note stateful candidates on it (`:hover::selection`), which the box did too; a restyle could now see an element flagged that was not before. No output moved.
