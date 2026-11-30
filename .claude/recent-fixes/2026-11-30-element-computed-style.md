# Element-owned computed style, first half: a style net, the element's own style, one BoxAdjust, pure pseudo-element matching

**Landed on `feat/element-style` (from `feat/dom-tree` at 3d57b3a3b, nothing pushed).** Plan stage 3 steps 1, 2, 3, 5 and (the baseline half of) 4. Steps 6-8 (selector services off `CssBox`, flipping the walk) are not done; why is below.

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

## Step 4: the baseline is a stored cascade result, not a second cascade

- **`FinishStyle`** (`DomParser.BoxAdjust.cs`) is everything the cascade does after var(): `BoxAdjust`, current color, relative font weight, declared line-height. Replaying it over every
  element's `CascadedStyle` across the 256 showcases (`ReplayTheCorpus`, `PEACH_STYLE_REPLAY=<file>`) gives back the style the load left, except for what is not a function of the style:
  `width`/`height` (layout writes the used values onto the box), `display` of content-visibility-skipped boxes (box generation), and a few table/multicol/math fixups (border and padding
  written by layout, `visibility: collapse`, math `vertical-align`, 4 `line-height` in acid2). So element style -> final style is a pure function for the cascade's own output, and
  the rest is box generation and layout, which a restyle keeps by taking a delta and not the new style whole.
- **`CssBox.CascadeResult`** is the style the cascade last made of the box (taken after `ResolveLogicalProperties`, so for every box the cascade reaches, text and anonymous boxes included,
  whether it made the style or took a shared one). `InteractionRestyler.BaselineOf` reads it before the cascade runs again, which is what the old state's cascade gave: the three places that ran the
  cascade under the old state to get a baseline (`InteractionRestyler.Restyle`, `ProbeUpdate`'s class/attribute edits and its style-sheet reload) no longer do. A box with no stored result (a
  wrapper box generation added after the cascade: about 1-7 per showcase) sends its restyle down the old path, run under the old state, and that path is kept for it.
- **Freshness rule.** The stored result is written by every cascade of the box and nothing else; an update that changes a box's style without cascading it (a host's `SetStyle`, an animation's
  sampled values, the delta itself) leaves it, which is the same as the old baseline run ignoring those. The one place the load changes what a cascade would now give is `FlattenDisplayContents`
  (a lifted item is blockified by its new parent): it refreshes the item's stored result. Enforced three ways: `VerifyStoredBaselines` (set by `VerifyIncrementalRestyle`, and for the whole
  process by `PEACH_VERIFY_BASELINES=1`) runs the old baseline too and throws if the two differ; `StyleDump` (the `VerifyIncrementalRestyle` check against a load) now includes each element's
  `CascadedStyle`; `TheStoredCascadeResultsAreWhatCascadingAgainGivesOverTheCorpus` (`PEACH_STYLE_STORED=<file>`) cascades every showcase again and lists boxes that differ or have none. With
  `PEACH_VERIFY_BASELINES=1` all four suites pass. The corpus listing differs only for `display: contents` documents (re-cascading the root passes no shell list, so a shell computes to
  `inline`; a restyle refuses shells) and for a few `contain`/`content-visibility` and acid2 boxes; none of those reach the stored path.

## Not done, and why

- **`StateDelta`, `AdoptStyleDelta` and `Classify` stay.** The delta is still how a restyle keeps what box generation and layout put on the box; only where its baseline comes from changed. The
  two delta loops (`InteractionRestyler.Restyle`, `AdoptStyleDelta`) differ in what they do around it (paint extents and transitions against the pinned flex/grid item sizes), so they were not merged.
- **The old-state run is kept for a restyle that reaches a box with no stored result.**
- **Steps 6-8** (selector services off `CssBox`, flipping the walk so the cascade iterates elements) are not started: they need the one-element-many-boxes cases (split inlines, table wrappers,
  display-contents shells, first-letter) decided first.
- `Element.CascadedStyle` stays write-only; the stored result that restyles read is the box's.

## Steps 6-8: audited, not started, and what blocks them

- **What step 6 would have to move.** The `node is CssBox` branches of selector matching (`CssData.cs`, `CssData.RuleSet.cs`, `ContainerQueryMatcher.cs`): noting stateful candidates (1298), `@container` conditions
  (1304, 1626: need a size container's laid-out size, so a box), shadow rule scope by `TreeScope` (1384, RuleSet 529), pseudo-element subjects (1459, 3067, RuleSet 203, 571), the quirks `:link`/sibling
  pseudo-classes (1922, 2527-2539, `QuirkSiblings` over boxes), `::slotted`/slot (2543), interaction state (2558: `InteractionState` is reached through `box.HtmlContainer`, which an `Element` does not
  have), placeholder-shown and form state (2551, 2565: already have an `Element` branch through `ElementStates`), `:empty` (2379). Form state, `:link` and placeholder already match on both; the rest need a
  document-level home (`Document` knows its mode, but not the container's interaction or size containers) or a box.
- **What blocks step 7 (the cascade iterating elements and writing an owned style).** Applying a declaration is not a function of an element: `CssPropertyRegistry.TrySet` (generated from the 429
  `html.propertyPath` entries of `css-properties.json`, validated against `CssBox` by `PPG010`/`PPG011`) writes the longhand through the box's own property (`box.Display`, `box.Width`...), and
  `CssValueParser` resolves em/ch/%/calc against the box (`ActualFont`, parent box, `ContainingBlock`...). An element-owned computed style therefore needs a style builder that is the target of the generator and the
  resolver in place of `CssBox` (and the same for `LegacyBox`, `ApplyCurrentColor`, `ResolveDeclaredLineHeight`, logical properties, `AssignCssBlock`'s snapshots for revert/revert-layer): a new target for every
  one of ~429 setters and the half of `DomParser` that applies declarations, not a re-keying. It is the first thing to decide before a flip, with the one-element-many-boxes cases (split inlines, table
  wrappers, display-contents shells, first-letter) as its next question. Step 8 (drop `ICssDomNode` from `CssBox`) follows from 6 and 7.
- **The old-state fallback.** The boxes that have no stored cascade result are mostly anonymous boxes made around others after the cascade (65 of 76 listing lines in the corpus), plus table repeat proxies and
  spacers (a restyle refuses those anyway). Giving the anonymous ones the style they were made with as their result is not safe: `PEACH_VERIFY_BASELINES=1` over `PeachBrackets.Scripting.Tests` throws
  (`StyleWrites_AreAppliedToTheLaidOutCopy_AndReadBackAsAFreshLoadWould`: the style such a box is made with is not what cascading it now gives), so the fallback stays.
- **The two delta loops** (`InteractionRestyler.Restyle` and `HtmlDocument.AdoptStyleDelta`) stay separate: what is shared is `StateDelta` and the changed-text handling; the rest (paint extents and transitions
  against the pinned flex/grid item sizes) is each one's own.

## Risks for the gates

- Output is unchanged for the 256 showcases (box hashes, geometry included). The change a page can see is **when a pseudo-element box is made on the indexed path**: after all the
  rules matched, where it was while the rules were still being matched. A rule that reads the element's boxes (`:empty`, `:has()` reading generated content) in the same gather could
  see a different tree; the `:empty`/`:has` tests and the corpus did not show one.
- `RecascadeForState` tells the subtree's boxes with a sink and clears it: a box that is cascaded again while the restyle holds a sink does not make its pseudo-element boxes,
  as before; a box outside the subtree is untouched.

- **A restyle's baseline is the style a box was last cascaded with, not what a cascade would make now.** They differ when something a cascade reads changed without the box being cascaded: the
  one such case found is a lifted `display: contents` item (handled); one that is not: a child that inherits from a parent whose style an animation adopted since the child was cascaded. The
  old baseline run inherited the parent's current (sampled) value, the stored one the parent's value at the child's last cascade, so a state change on such a child during an animation of its
  parent could apply the drift of the inherited property with the state's own change. No test has an animated parent with a restyled child; `PEACH_VERIFY_BASELINES=1` across the suites does not
  reach it. If a gate shows a restyle changing an inherited property it should not, this is the place.

## Verified (net10.0, Debug)

`PeachBrackets.Tests` 2139, `PeachBrackets.Engine.Tests` 20931, `PeachBrackets.Scripting.Tests` 754, `PeachPDF.Tests` 2275, all passing; corpus hashes identical to the build before
step 1 (also with `PEACH_STYLE_VERIFY`). Showcase PDF hashes not compared (Debug `Debug.Assert` in font subsetting), to be hashed in Release.
