# Shadow DOM: two views of one box tree, scoped sheets, and a pipeline that styles the tree scripts left

**The load-bearing idea.** The engine has no DOM beside the box tree, so a shadow tree hangs off its host (`ShadowRootInfo` in the box's rare state, `Root` a tag-less
box that is never a child of the host) and there are two views: the DOM (scripts, selectors) and the flat tree (cascade, layout, paint). `ShadowTrees.Flatten` makes the
flat tree after the style sheets are collected and before the cascade; what selectors and scripts ask is answered from `DomChildren`, `DomParentOverride` and `TreeScope`.
See [docs/architecture.md](../../docs/architecture.md#dom-tree-and-flat-tree-shadow-dom).

**The pipeline change that came first.** A page a script changed used to be `Serialize()`d and parsed again (`SetHtml`, reloads, the layout probe). That cannot carry a shadow
root and re-normalized what a script built (an implied `<tbody>`, `<p>` closed by `<div>`). `GenerateCssTreeFromRoot` is `GenerateCssTree` from `NumberElements` on, taking a tree;
`PipelineClone` copies the live tree (the pipeline rebuilds what it is given, so it must never be handed the live one), and `HtmlContainerInt` keeps a pristine snapshot
(`_treeSnapshot`) that reloads copy. Traps found by running it:

- **Foreign status is not copied.** `CssBox` works out `IsWithinForeignContent` in its constructor from the parent; a script-made `<mn>` appended to a `<maction>` has the status of
  a box made on its own. The old serialize-and-parse round trip repaired it from context; the copy must derive it from where the element is put (`CssBox.CreateBox(tag, parent)`),
  not `TakeForeignStatusOf(source)`. `mathml/presentation-markup/mrow/dynamic-mrow-like-001` caught it (the `maction`/`semantics` UA rule did not reach the children).
- **The parser did not end a `<style>` inside a `<template>`.** In the "in template" mode an end tag was ignored, so `</style>` never closed it and what followed became its child. Invisible
  while template content was hidden; fatal once it is a shadow tree (`<template shadowrootmode><style>…</style><p>` lost the `<p>`).
- `getBoundingClientRect().top` in the scripting tests includes the 20pt default page margin: compare two rects, not one to a constant.

**Scoping rides on `CssData` per scope**, not a scope id on every rule: each shadow root has its own `CssData` (the user agent's, plus its `<style>`/`<link>`s), and the cascade walk
picks `childBox.TreeScope?.StyleData ?? documentData` for each box. `@font-face`/`@keyframes`/`@property`/`@font-palette-values`/`@font-feature-values` are merged into the document's
registries; `@counter-style` is not (accepted gap). The selectors that cross the boundary are `ShadowSelector` and are matched with the tree they belong to in a `[ThreadStatic]`
`ShadowMatchState` (`:host` only matches for the tree whose rules are being applied, so a document's own `:host` matches nothing - Tailwind v4's `:root, :host` block still applies its `:root` half).
`AddShadowRules` orders the contexts: outer wins normal declarations, inner wins `!important`.

**Things that were wrong the first time.**

- `ICssDomNode.Parent` of a shadow tree's top-level box is the root box (`IsAnonymousWrapper` is false for it), not the host: sibling indexes and `:nth-child` must count the tree's own
  children. `:host > p` works because `:host` also matches the root box as the stand-in for the host.
- A slot is `display: contents` only in a shadow tree, through the internal `:-peachpdf-shadow-slot` pseudo-class; a plain `slot { display: contents }` would have spliced the callback holes of
  `IContainer.Html` fragments away and broken `Slot_*` tests that read the box tree.
- `::slotted(foo` (no closing parenthesis) is valid: the end of the selector closes the function. `dom/nodes/ParentNode-querySelector-All` has 8 subtests for it.
- Ordinals: `NumberElements` numbers an element, then its shadow tree, then its light children, before flattening. `ScriptDocument.DescendantsInShadowIncludingOrder` must stay in step.
- Events: at the target the capture listeners run before the others (the DOM Standard changed this); `composedPath()` is empty outside dispatch.

**Measured.** `shadow-dom` testharness 938 -> 9188 subtests of 10706 (most of it `getHTML`), `css-shadow` reftests 1 -> 23 (and 5 -> 76 with scripting), MathML scripting 274 -> 275
(`shadow-dom-mozilla-1066554`). No floor dropped in any module in any of the three modes.

**Not done**, see the accepted gaps: `slotchange`, manual slot assignment, focus delegation, `adoptedStyleSheets`, retargeting of hit tests and `activeElement`, custom elements.
