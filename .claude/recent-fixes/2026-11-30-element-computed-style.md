# Element-owned computed style, first half: a style net, the element's own style, one BoxAdjust, pure pseudo-element matching

**Landed on `feat/element-style` (from `feat/dom-tree` at 3d57b3a3b, nothing pushed).** Plan stage 3 steps 1, 2, 3 and 5. Step 4 (replace the baseline runs and the style
delta) and steps 6-8 (selector services off `CssBox`, flipping the walk) are not done; why is below.

## What is where now

- **Safety net (`BoxStyleCorpusTests`, Engine.Tests).** `Dump` is a text of every box of a laid-out document (what it is, display/position/float as generated and as
  computed, every computed property, custom properties, where it is and how far it reaches). `DumpTheCorpus` writes one hash per `.html` of a directory when
  `PEACH_STYLE_CORPUS=<dir> PEACH_STYLE_OUT=<file>` are set (the corpus is the harness's `--html-only` export: `dotnet run --project harness/PeachPDF.TestHarness -f net10.0 -- --html-only <dir>`,
  256 showcases; the Debug harness aborts on the font-subsetting `Debug.Assert` only when it writes PDFs). `PEACH_STYLE_VERIFY=1` also runs every document with
  `DomParser.VerifySharedStyles` on, so each style the cascade shares (siblings, matched-properties cache, inherited-only) is compared with the one it would have made. A change
  that must not move a box is checked by diffing the file against one a build before it wrote: every step here left the 256 hashes unchanged, with and without verification.
- **`Element.CascadedStyle` / `PseudoCascadedStyles` (`Dom/ElementStyle.cs`, internal, write-only).** Taken in `CascadeApplyStylesAlongPath` right after step 9 (var() resolved) and
  before `BoxAdjust`, so it is what the element computes to and not what the box was made into: a positioned `span` is `inline` on the element and `block` on the box, a flex item
  likewise, `float` is kept on the element. Boxes that adopt a shared style (`MatchedPropertiesCache.Entry.ElementStyle`, `SiblingStyle.ElementStyle`) record the shared element
  style too. A pseudo-element's goes under its originating element by name (`before`, `after`, `marker`, `first-letter`, `placeholder`). Later steps of the cascade (current color,
  relative font weight, declared line-height, logical properties, placeholder style) still change the box style after this point, so it equals the box's only for what they leave;
  `ElementCascadedStyleTests` pins the properties they do not touch. Nothing reads it yet.
- **`DomParser.BoxAdjust` (`DomParser.BoxAdjust.cs`, `DomParser` is now partial).** Steps 10-12 are one call (`LegacyBox.Resolve`, `BlockifyPositionedBox`, `NormalizeFlexOrGridItem`,
  `NormalizeFixedInContainment`, `ResolveDisplayContents`), and the helpers they use, the `display: contents` splice (`FlattenDisplayContents`, `DropBoxModel`) and the declarative path's
  `BlockifyPositionedBoxes` moved with them verbatim. Each stays idempotent on a style it already adjusted (blockify of block, a shell is recorded once), which is what a re-run needs.
  `SetGeneratedDisplay`/`Position`/`Float` were not folded in: they are box-generation facts made after the cascade (block-in-inline splits, wrappers, auto-skip, footnote bodies), and
  they are not functions of (element style, parent display, containment).
- **Pure pseudo-element matching.** `CssData.DoesSelectorMatch(PseudoElementSelector)` adds the name to `box.PseudoMatch` (`PseudoMatchSink`: names, whether to make the boxes, where
  to put the names of the ones it would make) and returns. `GatherMatchedRules` owns the sink unless a caller set one, and makes the boxes (`TakePseudoElements`) once the rules are
  known, for both the indexed set (the default) and the legacy one. `CompareStatefulMatches` sets a probe sink; `RecascadeForState` sets a no-create sink on the boxes it re-cascades
  (the cascade of a box goes on to its children, so each is told). `_pseudoRequests`, `_creationProbe` and `WithoutPseudoElementCreation` are gone. Before this the indexed path made
  the box while it was matching (the `_pseudoRequests` list only existed on the legacy path); now it is made after, as the 2026-11-29 note meant.

## Trap

- `RecascadeForState` must tell **every box of the subtree**, not only its root: `CascadeApplyStyles` cascades the children too, and a child with no sink makes its `::before` box.
  `ComparingTheMatchesUnderTwoStates_AddsNoBoxToTheTree` and `EveryElementOfTheCorpus_RestylesTheSameAsLoadingAgain` (the one with a generated `::after`) caught it.

## Not done, and why

- **Step 4: the baseline and `StateDelta` stay.** The delta needs "what the cascade says under the old state" for every box of the restyled subtree, text and anonymous boxes
  included; today it gets it by running the cascade under the old state. Reading it from a stored result instead (the element's `CascadedStyle`, or a per-box copy taken after the
  cascade) is right only if every in-place path that changes a box's style keeps that copy fresh (style attribute writes, class changes in `ProbeUpdate`, form restyles, animation
  application, transitions): any that does not makes the delta apply a stale difference. And `CascadedStyle` is taken *before* the adjustments that run after step 9, so a delta of
  element styles is wrong for exactly the properties those resolve (a state that changes `color` changes what `currentcolor` borders compute to). The corrections the load makes after
  the cascade (inline holding blocks, the wrapper of an absolutely positioned image, items lifted out of `display: contents`) are not in `BoxAdjust` either; they are why the delta
  keeps what the box has for every area the two runs agree on. A faithful replacement needs the post-step-9 resolutions re-runnable and a freshness rule for the stored copy; that is
  a change of its own, not a swap.
- **Steps 6-8** (selector services off `CssBox`, flipping the walk so the cascade iterates elements) depend on step 4's re-runnable pipeline and on the one-element-many-boxes cases
  (split inlines, table wrappers, display-contents shells, first-letter); not started.
- `Element.CascadedStyle` is not kept fresh by the in-place paths that restyle without a full cascade (an interaction restyle re-cascades, so it is; a style attribute write through
  `StyleUpdater` is not). It is write-only for now for that reason.

## Risks for the gates

- Output is unchanged for the 256 showcases (box hashes, geometry included). The change a page can see is **when a pseudo-element box is made on the indexed path**: after all the
  rules matched, where it was while the rules were still being matched. A rule that reads the element's boxes (`:empty`, `:has()` reading generated content) in the same gather could
  see a different tree; the `:empty`/`:has` tests and the corpus did not show one.
- `RecascadeForState` tells the subtree's boxes with a sink and clears it: a box that is cascaded again while the restyle holds a sink does not make its pseudo-element boxes,
  as before; a box outside the subtree is untouched.

## Verified (net10.0, Debug)

`PeachBrackets.Tests` 2139, `PeachBrackets.Engine.Tests` 20929, `PeachBrackets.Scripting.Tests` 754, `PeachPDF.Tests` 2275, all passing; corpus hashes identical to the build before
step 1 (also with `PEACH_STYLE_VERIFY`). Showcase PDF hashes not compared (Debug `Debug.Assert` in font subsetting), to be hashed in Release.
