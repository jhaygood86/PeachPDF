# Shadow DOM lacks focus delegation, hit-test retargeting, `ShadowRoot.styleSheets` and reference targets

What is built: declarative and scripted shadow roots, slots (named, manual, `slotchange`), scoped style sheets and `adoptedStyleSheets`, `:host`/`::slotted()`/`::part()`, the event
path, `getHTML`, `template.content`, `activeElement` retargeting ([docs/peachbrackets-scripting.md](../../docs/peachbrackets-scripting.md#shadow-dom)). What a `shadow-dom`
testharness run still fails on, by cause:

- **`delegatesFocus` and focus navigation**: the flag is stored and serialized, but focus is not delegated to the first focusable part, `:focus-within` on a host, and sequential
  focus navigation through slots (`shadow-dom/focus*`) are not done.
- **Hit tests across a boundary**: `elementFromPoint`/`caretPositionFromPoint` and `offsetParent` do not retarget to the host.
- **`ShadowRoot.styleSheets`** and the rule objects of a constructed sheet (`cssRules` entries are `{ cssText }` only); `shadowrootadoptedstylesheets` (the declarative form).
- **`reference-target`** (`shadowrootreferencetarget`, `ariaLabelledByElements` across a boundary): tentative, not implemented. Accessibility id references (`aria-labelledby`, `<label for>`)
  do stay inside their tree.
- **`@counter-style` in a shadow tree's sheet** is not merged into the document's registry (`@font-face`, `@keyframes`, `@property`, `@font-palette-values` and `@font-feature-values` are).
- A `Range` with a boundary in a shadow tree is not shadow-aware (`RootOf`/`IndexOf`).

**Why not now:** each is a feature of its own and none changes what is printed. Raise the floors in `wpt/wpt-floors-dom.json` and `wpt-floors*.json` (`shadow-dom`, `css-shadow`) as they close.
No GitHub issue is filed yet: file one per item before building it.
