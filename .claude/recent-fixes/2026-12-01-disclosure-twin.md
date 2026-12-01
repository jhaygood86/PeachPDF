# Disclosure twins: one alive at a time, dropped on relayout, and made from the page as the host has it

**Landed on `feat/disclosure` (from `feat/dom-tree` at b35d718e2, nothing pushed).** Plan stage 4, D0 to D2. D3 (the in-place `ToggleDetails`) was deliberately not done; why is below.

## What changed

- **D0, goldens first (`PeachBrackets.Tests/DisclosureTests`, `PeachBrackets.Engine.Tests/.../DisclosureTwinLifetimeTests`).** Nothing is written down as a number: the content a closed `details`
  offers is a crop of the same page loaded with that `details` open, and the content an open leaf offers is a crop of the page loaded closed (pixel for pixel, same render context). Cases:
  closed, open leaf, mixed order (open ones first), nested closed, open inside open (not offered), a later page of a paged document, a host-opened `details` before the request, relayout
  offering the same disclosures again, and the refusal of a stale or foreign disclosure. The lifetime test reads two internals, `LiveDisclosureTwins` and `DisclosureTwinPeak`. At D0 the
  attribute-edit test pinned the old behavior (the twin ignored the edit) and the lifetime test pinned "one twin per disclosure kept until the next request"; D1 and D2 flipped exactly those two.
- **D1, one extra document at most.** `HtmlDocument` holds a one-slot `_twin` keyed by what it was made for (every closed `details` opened, or one open leaf, by source ordinal). Placement
  asks for each twin in turn and reads it, and `PaintDisclosureAsync`/`PaintDisclosureHeadingAsync` ask for the twin of their disclosure, which is the slot's or is made again. The slot is
  released when the document is laid out again (both places `_disclosures` is reset), and on dispose. Peak extra documents: 17 to 1. `PageDisclosure.Twin` (internal) is now an int
  `TwinKey`. The public surface did not change: `Twin`, `TwinPageIndex` and `Source` were already `internal`, so `PublicApi.txt` and PeachPDF needed nothing (`PdfGenerator` still calls
  `GetDisclosuresAsync` once and paints in the order it is given).
- **D2, the real state in the twin.** A twin gets `AttributeOverridesForReload()` (the host's attribute edits, form state and open/closed choices, which are keyed by `Element`) translated to
  source ordinals by walking the live box tree (a twin parses the source again, so its elements are other objects), then the disclosure's own `open` override on top. Before this a
  class, a typed value or another `details` the host had opened was missing from the content a reader shows.

## Costs and traps

- **A twin is laid out twice where it used to be once.** The paint is lazy (the canvas it draws on exists only when `PdfFormBuilder` asks, and `Canvas` has no recorder to replay), so a
  twin made for placement is gone by the time its content is painted unless it is the one in the slot. Placement therefore goes closed twin first and open leaves from the last to the
  first, leaving the first leaf's twin in the slot for the first paint. A document with `L` collapsible leaves does about `2 * (L + 1) - 1` layouts instead of `L + 1`, never more than one
  alive. A host that cares about the time more than the memory is the case for D3 below, or for a recorded-canvas type in `PeachDrawing.Core`.
- **The canvas given to a paint call measures the twin made again for it.** `LayoutAsync` needs a measuring canvas and the caller's from `GetDisclosuresAsync` may be disposed by then
  (`PdfGenerator` disposes it right after). Nothing is drawn by measuring; the PDF showcases written with details were byte-identical (see below).
- **The paint order of leaves is the placement order reversed.** `found` is assembled so the leaves keep document order and the closed ones follow, as `OrderByDescending(InitiallyOpen)` made it.

## D3 not done, and why

An in-place toggle that restores the page was judged too risky and, in one case, not byte-identical, which was the condition for doing it:

- **The all-at-once twin and one-at-a-time toggling are different pages in a paged document.** The closed twin opens every closed `details` together, and the region the PDF stores for one
  is cut at that twin's position and page. Opening one at a time moves later content less, so a `details` that straddles a page in one and not in the other paints differently. The plan
  calls one-at-a-time "more faithful", but it changes the PDF of such documents, so it cannot be verified as a no-change refactor.
- **`SetOpenAsync`/`RestyleAsync` is a reload, not an in-place flip.** Toggling the live document through it re-parses the source, rebuilds the box tree, carries scroll/focus/animation state and
  starts transitions; there is no `ToggleDetails` that flips `[open]`, hides the `IsDetailsContent` children and recascades the summary marker on the same tree. Writing one means a second
  path through the cascade and layout that the main tests do not cover.
- **The paint would mutate the live document.** Painting is called lazily from a PDF builder (or a view), so the page would be toggled, laid out, painted and restored inside a paint call, with the
  main document's pages, annotations, links, accessibility tree and tags all invalidated and rebuilt, and layout determinism after restore (container-query convergence, `content-visibility:auto`,
  counters, `AnimationClock`) is not something a golden of 11 documents proves.

If D3 is revisited: do it on a `Probe` copy of the tree (the script probe machinery already lays out a copy), not on the live one, and decide first whether the PDF is allowed to change for
paged documents.

## Evidence

Debug, net10.0, from `src/`: `PeachBrackets.Tests`, `PeachBrackets.Engine.Tests`, `PeachBrackets.Scripting.Tests`, `PeachPDF.Tests` all green after each step. A throwaway test rendered seven
documents with details (closed, open, mixed, nested, 14 on several pages, with form inputs, 20 open leaves) to PDF with `CompressContentStreams = false`, before D1 and after it; with the creation
dates, ids, font subset tags and annotation GUIDs normalized the files were identical. The two edit tests (class on the `details`, class on the content after an open one) fail without D2.
