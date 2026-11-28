# Shadow DOM lacks `slotchange`, manual slot assignment, focus delegation, `adoptedStyleSheets` and hit-test retargeting

What is built: declarative and scripted shadow roots, slots, scoped style sheets, `:host`/`::slotted()`/`::part()`, the event path, `getHTML`
([docs/peachbrackets-scripting.md](../../docs/peachbrackets-scripting.md#shadow-dom)). What a `shadow-dom` testharness run still fails on, by cause:

- **`slotchange`** and `slot.assign()` (manual slot assignment): a slot's assigned nodes are worked out on demand; nothing observes them changing. About 70 subtests.
- **`delegatesFocus` and focus**: focus is not delegated into a shadow tree, `document.activeElement` and `ShadowRoot.activeElement` are not retargeted, `:focus-within` on a host,
  and sequential focus navigation through slots (`shadow-dom/focus*`).
- **`adoptedStyleSheets`**, `ShadowRoot.styleSheets` and `shadowrootadoptedstylesheets`: a shadow tree's sheets are its `<style>` and `<link>` elements only.
- **`elementFromPoint`/`caretPositionFromPoint`/`offsetParent` across a boundary**: hit tests return the inner element, not the host, and `offsetParent` does not skip to the host.
- **`template.content`** (a real fragment) and `cloneNode`/`importNode`/`adoptNode` of a shadow root's clonable/serializable rules.
- **`reference-target`** (`shadowrootreferencetarget`, `ariaLabelledByElements` across a boundary): tentative, not implemented.
- **`@counter-style` in a shadow tree's sheet** is not merged into the document's registry (`@font-face`, `@keyframes`, `@property`, `@font-palette-values` and `@font-feature-values` are).
- A shadow tree's own `@page` rules, `@import` of a sheet by a `<style>` in it, and `<link rel=stylesheet>` prefetch are not special-cased.

**Why not now:** each is a feature of its own and none changes what is printed. Raise the floors in `wpt/wpt-floors-dom.json` and `wpt-floors*.json` (`shadow-dom`, `css-shadow`) as they close.
No GitHub issue is filed yet: file one per item before building it.
