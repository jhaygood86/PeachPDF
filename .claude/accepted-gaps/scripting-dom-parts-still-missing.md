# The script DOM still lacks custom elements and a few small interfaces

`PeachBrackets.Scripting` now has comment, processing-instruction, CDATA and document-type nodes, `Attr` nodes with namespaces, other documents
(`createHTMLDocument`, `createDocument`, `DOMParser`, iframe `contentDocument`), live collections, `MutationObserver`, `Range` and `Selection`
(see [docs/peachbrackets-scripting.md](../../docs/peachbrackets-scripting.md)). What the `dom/` web-platform-tests still fail on, by cause:

- **custom elements**: no `customElements` registry, no upgrade of an element. (Shadow DOM is built: see
  [the shadow DOM gap](shadow-dom-slotchange-manual-assignment-focus-and-adopted-style-sheets.md) for what it still lacks.)
- **`Observable`** (`dom/observable`, about 220 subtests), **`StaticRange`**, **`moveBefore`**, `createValueRange`/`OpaqueRange`, `Element.animate`.
- **`ProcessingInstruction` pseudo-attributes** (`dom/nodes/processing-instruction-attributes*`) and the `DOMTokenList` iteration helpers.
- **Event dispatch details**: `passive` listeners and the default-passive touch/wheel events (`dom/events/passive-by-default.html`).
- **Namespaces live on the script side** (the wrapper of each element and attribute), not in the box tree; a script that builds XML in the page's own
  document sees it come back as HTML elements of the same names.
- The per-script memory limit (256 MiB) stops the largest `Range-set.html` style loops one test short.

**Why not now:** each is a feature of its own and none is needed to print a page. Raise the floors in
`wpt/wpt-floors-dom.json` as they close. No GitHub issue is filed yet: file one per interface (custom elements, `Observable`) before
building it.
