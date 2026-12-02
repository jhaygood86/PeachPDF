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

## Design: the cascade writes an element-owned style (decided, in stages; none past stage A is done)

What the code looks like today, measured: `CssBox.StyleProperties.g.cs` has 329 generated accessors and they touch exactly three things - the box's `_computedStyle`, `HtmlContainer?.StyleTransitions` (the container's
interning cache for areas) and, for 38 of them, `DerivedStyle.InvalidateX()` (the box's layout-derived values). `CssPropertyRegistry.g.cs` (6904 lines) takes `CssBox box` for every `Set_X`/`Get_X`; the 17 `customSetter`s
use `{box}`, `{value}` and `{parser}` only. `CssValueParser` (3197 lines, 15 `CssBox box` parameters) resolves em/ch/%/calc/`var()` against the box. `DomParser.CascadeApplyStylesAlongPath` reads from the box, besides the style:
its tag and attributes (`HtmlTag`), its parent box's style (inheritance, item-container tests), its kind (`GetType()` keys both caches), its container (media, sizes, interaction), and many `box is CssBoxX` tests.

1. **The target: `StyleCarrier`.** A new abstract base of `CssBox` that owns `_computedStyle`, `ComputedStyle`, `AdoptComputedStyle`, `ResetComputedStyleToInitial`, a `Transitions` field (the container's cache, set where `HtmlContainer`
   is) and a `Derived` field (null on a builder). The generator emits the 329 accessors into `StyleCarrier` (`StylePropertiesEmitter` names the class; `DerivedStyle.InvalidateX()` becomes `Derived?.InvalidateX()`, a null test
   and no virtual call, so the cascade's hot writes cost what they did) and `CssPropertyRegistry` takes `StyleCarrier` (`SymbolValidator` checks `propertyPath`/`csharpDataType` against `StyleCarrier`, PPG010/PPG011 unchanged in kind).
   `StyleBuilder : StyleCarrier` is the element's: `Build()` gives the immutable `ComputedStyle`. The hand-written style helpers in `CssBox.StyleProperties.cs` that read only the style move down with it; the ones that read the
   box (`ActualFont`, `ParentBox`) stay. `customSetter` tokens `{box}` become `{target}` (a `StyleCarrier`); the 17 are checked to touch nothing but carrier members, and a setter that needs more is split or kept on the box path.
2. **Resolution context.** `CssValueParser` takes a `StyleResolution` (parent `ComputedStyle`/`DerivedStyle` for inheritance, the root and parent font sizes and the font itself for em/rem/ch/ex/lh, viewport and container query units,
   the container's counters and quirks mode) instead of the box. Lengths that need layout (a percentage of the containing block, `calc()` with one) stay unresolved strings in the style, as they are in `ComputedStyle` today;
   what is resolved at cascade time is exactly what `CssValueParser` resolves at cascade time now (font-size to pt, line-height, `currentcolor`), so the element style holds no layout value.
3. **After var().** `LegacyBox.Resolve`, `ApplyCurrentColor`, `ResolveRelativeFontWeight`, `ResolveDeclaredLineHeight` and `ResolveLogicalProperties` are rewritten over `StyleCarrier` + the resolution (the replay over the corpus shows they are
   functions of the element's style and its parent's), and the revert/revert-layer snapshots (`SnapshotProperties`) read a carrier. `FinishStyle(carrier, parentStyle, parentIsItemContainer, containment)` is then the one
   re-runnable function; `BoxAdjust` already reads only the style, the parent's display, and `AppliesLayoutOrPaintContainment(ancestor)`, which is an ancestor-style test.
4. **One element, many boxes.** The cascade runs once per element (and once per pseudo-element it has, named as `PseudoCascadedStyles` is) and stores the carrier's style on the element. Every box made of the element - split inline
   parts, the table box and its wrapper, a display-contents shell, the first-letter box - starts from the element's style (`AdoptComputedStyle`) and applies `FinishStyle`/`BoxAdjust` for its own place; a wrapper or an anonymous
   box inherits from its parent's final style as today (`inheritedOnly`). Layout-written values (`width`/`height` used values, `WidthBeforeItemPin`, the display a block-in-inline split sets) are written to the box after the
   adoption and never to the element style: `CascadedStyle` is taken before them, which is also why a restyle's baseline is a box's own `CascadeResult`.
5. **Caches.** `MatchedPropertiesCache.Entry` already carries `ElementStyle` and `SiblingStyle` too; the entries key over (tag, box kind, `before` style, item-container flag, rules) and become (tag, element kind, inherited style, item-container flag, rules),
   which the element has (its tag and kind) without a box. A hit sets the element's style from the entry and the box adopts it through `FinishStyle`.

**Order and the check at every stage.** A: `StyleCarrier` and the generator (CssBox derives; no behavior change; golden tests of the generator updated; benchmark the cascade before and after). B: the resolution context, with `CssValueParser`'s
box overloads forwarding to it. C: the cascade writes a `StyleBuilder` for each element *beside* the box cascade and asserts the two styles equal (property by property, under `PEACH_STYLE_VERIFY` over the corpus and `PEACH_VERIFY_BASELINES`);
nothing reads the builder's result. D: boxes read the element's style and apply `FinishStyle`; the old box path stays behind a switch and runs side by side until the assertion has held over the corpus and the suites. E: selector services off
`CssBox` (interaction state through the `Document`, `@container` through size containers keyed by element, shadow scope, pseudo subjects, quirk siblings on elements, slot/`::slotted`, `:empty`), asserted against the box matchers in the
same way. F: delete the box paths, then `ICssDomNode` from `CssBox` if nothing else needs it. Each is its own commit; box-style corpus hashes must not move.
## Stage A of the design is done: `StyleCarrier`

- `CssBox` now derives from `StyleCarrier` (`Html/Core/Dom/StyleCarrier*.cs`), which owns `_computedStyle` (and `_rare`, where the logical longhands live), `ComputedStyle`/`AdoptComputedStyle`/
  `ResetComputedStyleToInitial`, the 329 generated accessors (`StylePropertiesEmitter` now emits `partial class StyleCarrier`, with `Transitions` and `Derived?.InvalidateX()` where it had
  `HtmlContainer?.StyleTransitions` and `DerivedStyle.InvalidateX()`), the hand-written `RunningElementName`/`TextUnderlineSide`/`FontFamilyList` and all of the logical-properties code.
  `CssPropertyRegistry` takes a `StyleCarrier` (`TrySet`, `Get`, every `Set_X`/`Get_X`, the two dictionaries). The generator's symbol validation is unchanged: it reads `CssBox`'s members
  including its bases, so `propertyPath` and `csharpDataType` are still checked against what the box (now: the carrier) really has.
- The carrier's abstract surface is the seam the resolution context (stage B) fills: `HtmlContainer`, `UsesDarkColorSchemeNow`, `NoEms`, `NoEmsTextIndent`, `ResolveFontSizeValueComputation`,
  `ResolveLineHeightValueComputation`, `MathDepthDeclared`, and the two virtuals `Transitions` and `Derived` (null on a carrier with no derived values). A builder is a `StyleCarrier` that implements these
  against a resolution context instead of a box; none exists yet.
- No behavior change: the corpus hashes of the 256 showcases are the same, all suites pass (`PeachPDF.SourceGenerators.Tests` 135, goldens updated for the class name, the `Derived?.` form and the carrier
  parameter). The cascade benchmark (`PEACH_CASCADE_BENCH`, 300 blocks / about 3,000 elements, parse + cascade, Debug, a busy machine) is 211-256 ms median before and 196-224 ms after (best 176-194 and
  158-177): no regression; the one virtual call per accessor write (`Transitions`, and `Derived` for the 38 that invalidate) did not show.
- **Stages B-F are not started.** B (a `StyleResolution` that `CssValueParser` and the carrier's `NoEms*`/`Resolve*ValueComputation` take instead of a box) is next; the other stages follow the order above.

## Stage B is done: the derived values and the length parsing run over a `StyleCarrier`

- `DerivedStyle` is `record DerivedStyle(StyleCarrier Owner)`. The carrier gained what the derived values read of their owner - `DerivedStyle`, `ParentCarrier`, `HasElement`, `IsScreenMedia`, `Language`, `IsInlineBoxSplitByBlock`,
  the two font registries, `GetViewportUnitBasis`, `GetContainerRelativeUnitBasis`, `GetCachedFont`, `GetCachedFontForCodepoint`, `GetActualColor`, and `GetEmHeight`/`GetRemHeight`/`PaddingApplies` as concrete members - each
  an abstract member `CssBox` overrides. The four `CssValueParser.ParseLength` overloads (`Length`, `LengthOrCalc`, `LengthOrUnitless`, `string`) take a `StyleCarrier`. The root-element search of `rem` and the parent chain of
  `font-weight`, `text-align` and `line-height` walk `ParentCarrier`. What is layout or paint (`GetActualBorderWidth`, `ForcedColorsAdjuster`, transforms, `Size`, `ContainingBlock`, `ActualBoxSizing*`, `FormulaOwner`) is reached through
  `DerivedStyle.Box` (`(CssBox)Owner`): a carrier that is not a box has none of it, which is right for a style no layout is made of.
- Nothing changed in output: the 256 corpus hashes are the same, the suites pass, and the cascade benchmark (`PEACH_CASCADE_BENCH`) reads 205 and 257 ms median (best 171, 178) against 196-224 before: noise on a busy machine.

## What the next retype hits (tried, reverted)

Retyping the apply helpers (`AssignCssBlock(s)`, `ApplyAuthorRulesInLayerBands`, `AssignCustomPropertyDeclaration`, `ResolveDeferredVarProperties`, `TranslateAttributes`, `CssUtils.Get/SetPropertyValue`, `ApplyCurrentColor`,
`SnapshotProperties`) to take the carrier gives about 45 errors in `DomParser.cs` and `CssUtils.cs`, and they are not one problem: `ParentBox` (to `ParentCarrier`), the custom-property storage
(`CustomProperties`, `CustomPropertiesForWrite`, `ShareCustomProperties`: these move to the carrier), `UsesSiblingPosition` and the `ICssDomNode` conversions that `var()` resolution makes of its box (`sibling-index()`),
`IsWithinForeignContent` and `HtmlTag` in `TranslateAttributes`, and a dozen callees typed `CssBox` that each repeat the exercise (`LegacyBox.TryApply`, the presentational-attribute translations by tag, the font and
url helpers). Each is mechanical and none changes output, but together they are the size of the cascade's apply half, and only after them does a builder have something to be the target of. It was reverted to keep the tree at the
stage B state, which is green.

## Stages B-F measured, and why they are not started

What stage B (the resolution context) turned out to need, counted on the code after stage A:

- `DerivedStyle` (`record DerivedStyle(CssBox Owner)`, 2437 lines) reads its owner in 56 places through about 20 members: `GetCachedFont`/`GetCachedFontForCodepoint`, `GetActualColor`, `HtmlContainer`, `ParentBox`,
  `ActualBoxSizingWidth/Height`, `IsScreenMedia`, `Size`, `ContainingBlock`, `PaddingApplies`, `Language`, `IsInlineBoxSplitByBlock`, `GetViewportUnitBasis`, `GetContainerRelativeUnitBasis`, `FormulaOwner`,
  `FontSize`, `FontFamily`, `FontPaletteValuesRegistry`, `FontFeatureValuesRegistry`, `TabSize`. Typing the owner as `StyleCarrier` gives 35 errors: about a dozen of them are those members (they would become abstract
  or virtual on the carrier, the layout-time ones - `Size`, `ContainingBlock`, `ActualBoxSizing*` - answering nothing for a carrier with no layout), and the rest are `CssValueParser.ParseLength(.., CssBox)` calls.
- `CssValueParser`'s box parameter (15 methods, 3197 lines) reaches only `GetEmHeight`, `GetRemHeight`, `DerivedStyle`, `GetViewportUnitBasis`, `GetContainerRelativeUnitBasis` and `HtmlContainer` for lengths, and layout
  geometry (`Bounds`, rectangles, `Width`) for transforms, which is layout-time and stays on the box. So stage B is a bounded job (the 20 members on the carrier, `ParentBox` as `ParentCarrier`, the length overloads over
  the carrier) and it is the next thing to do; it changes no output and the corpus is the check.
- It is not enough for stage C. `CascadeApplyStylesAlongPath` uses 30 distinct box members; 14 are the style (`ComputedStyle`, `AdoptComputedStyle`, `Display`, `Position`, `InheritStyle`, `ResetComputedStyleToInitial`,
  `ResolveLogicalProperties`, `CustomProperties`, `ShareCustomProperties`, `CascadeResult`, ...) but the rest are the tree and the box's own state: `Boxes` (the pseudo-element and shell effects), `ParentBox`, `HtmlTag` (19 uses:
  attributes, `style`, the cache keys), `ShadowRoot`, `AssignedSlot`, `TreeScope`, `IsShadowSlot`, `MatchesFirstLetterSelector`, `HasStatefulCandidates`/`HasRelationalStatefulCandidates`, `PlaceholderStyleProcessed`,
  `FirstLineProcessed`, `WasBlockLevelBeforeBlockification`, `UsesSiblingPosition`, `GetType()` (the key of both caches). Selector matching runs on the box as `ICssDomNode` and notes its candidates on it. A cascade over
  elements first needs (1) the selector services on elements (step 6: interaction state, `@container`, shadow scope, slots, quirk siblings, `:empty`, pseudo subjects), and (2) the cascade split into the style it
  computes for an element and the effects it has on the box tree (the pseudo-element names, the shell, the first-letter mark, the stateful-candidate flags, the sibling-position use) reported as output, as the pseudo-elements
  already are (`PseudoMatchSink`). Only then can a `StyleCarrier` that is not a box take the apply steps.
- Order that follows from this: B (de-box `DerivedStyle` and the length parsing) -> step 6 on elements with a side-by-side assertion per service -> the effects of the cascade as output -> C (a builder cascade beside the box
  cascade, equality asserted over the corpus) -> D -> F. Each is its own change; none was started past A because B alone is a day of work with nothing to read it yet, and the rest depends on 6.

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

## StyleBuilder and the retype of the cascade (stages B and C)

- The cascade's writing phases are two methods over a `StyleCarrier`, not a `CssBox`: `DomParser.StartStyle` (initial values, inheritance, the `th` and quirks-table rules)
  and `DomParser.ApplyDeclarations` (user-agent, hints, author, `style`, animation, important, `var()`). `CssUtils`, the declaration helpers, the legacy attribute
  translation, the animation origin and its interpolation, `LegacyBox`, `NoEms`/font-size resolution, `InheritStyle`, custom-property writes, declared line-height,
  the unit bases, font and color lookups all live on the carrier now. What a style with no layout cannot answer (a container's size, a translate's reference size)
  answers nothing known: container units stay lazy, a transform mix declines.
- `StyleBuilder` is the carrier for one element with no box. In the check mode (`DomParser.VerifySharedStyles` set) every element's style is made again on a builder, inheriting from
  the builder of the nearest ancestor box that had one, and compared property by property with its box's style at step 9 (before `FinishStyle`); a difference throws. `FinishInheritedStyle`
  (current color, relative font weight, declared line-height) is run on the builder too, because those are what a child inherits. `StyleBuilderCascadeTests` pins that the comparison happens.
- Trap: the nearest-ancestor rule has to skip boxes that are no element's (the root box, text, anonymous boxes); an element whose parent element was not checked is skipped, not compared.
- Not done: matching (`GetUserAgentStyleRules`/`GetAuthorStyleRulesForCascade`) still takes the box, the caches and pseudo-element handling are box-side, and boxes do not read the
  builder's style yet. Next: selector services on elements, then flip the walk, then delete the box paths.

## Selector services on elements (step 6, first part)

- What a selector asks of the page that is not in the markup is answered for an `Element` as for its box: the interaction pseudo-classes (through `Document.LayoutContainer`, the layout container
  a retained or scripted document is linked to), the quirks-mode `:hover`/`:active` exception, the three quirks sibling pseudo-classes, the shadow slot, `:host`, `:host-context`, `::slotted()` and `::part()`
  (`ShadowStyleMatching`, with `ShadowRootInfo.DomRoot` and `ShadowRoot.LayoutScope` linking a tree both ways), and the tree a rule is scoped to (`TreeScopeOf`). `DomParser.AddShadowRulesOfElement` finds the
  rules that cross a boundary for an element; `SelectorServicesOnElementsTests` compares each answer with the box's.
- Trap: a `@container` rule is answered from the boxes (the nearest container is a laid-out ancestor), so for an element it does not match until container queries are answered for elements
  (`GetShadowRulesForCascade` says so in a comment). Stateful-candidate noting and pseudo-element subjects are still box-only.

## Container queries for elements (step 6, second part)

- A `@container` rule is now answered for an `Element` too (`ContainerQueryMatcher.FindContainer`, `AppliesTo`): the nearest ancestor in the flat tree (the slot the element is assigned to, the host when its parent
  is a shadow root) whose computed style makes it a container, read through a `StyleBuilder` that adopts the ancestor's `Element.CascadedStyle`; its size is `ContainerQuerySizes.TryGet(element)`; `style()` conditions read
  the same style (`IStyleQueryCondition.Check` takes a `StyleCarrier`). An SVG element skips the check, as an SVG node always did.
- This replaces the earlier note that such a rule does not match an element. Trap: the walk passes over an ancestor with no cascaded style yet, which only a top-down cascade makes impossible.
- Still box-only: stateful-candidate noting and pseudo-element subjects.

## Stateful candidates for elements (step 6, third part)

- A rule that reads the interaction state noted as a candidate for an element is kept on the `Element` (`HasStatefulCandidates`, `HasRelationalStatefulCandidates`, `NoteStatefulCandidate`), as it is on its box, by
  the same line of `CssData.PassesCandidateFilters`. Nothing reads the element's flags yet: `InteractionRestyler` still reads the box's, until the walk flips.
- Trap found by the parity test: the box is also noted by the user-agent gather (the `html` element by a user-agent rule on `:focus-visible`), so an element has to be matched against both the user-agent and the author rules before
  its flags equal its box's.
- Only pseudo-element subjects are still box-only among the selector services.

## Pseudo-element subjects for elements (step 6, last part)

- A rule whose subject names a pseudo-element (`p::before`, `li::marker`, `a::first-letter`) matched against an `Element` now says so instead of failing: the rest of the compound is matched against the element and the
  pseudo-element's name goes to the element's own `PseudoMatch` sink, which `CssData.GatherMatchedRules` installs and drains into `Element.MatchedPseudoElements` (in the order found, once each). An element has no box to hang
  the pseudo-element on, so what is made of the names (a box, a style record, nothing) is whoever asked's business: the same split the box path already had (`PseudoMatchSink.CreateBoxes`).
- `MatchesAsPseudoSubject`/`MatchesAsFirstLineSelector` (`::first-line`, `::selection`, `::highlight()`) take any node, not a box.
- A `content: none` pseudo-element is named by the match and has no box: whoever makes the boxes decides, as it does for boxes.
- With this every selector service the cascade asks for is answered for an element as for its box; what is left of step 6 is deleting the box branches once the cascade iterates elements.

## The element cascade beside the box cascade (step 7, first part)

- `ElementCascade` (Html/Core/Parse) runs the cascade over the elements of a DOM with no box: each element's style is made on a `StyleBuilder` that inherits from its flat-tree parent's builder, from the rules `CssData`
  matches for the *element* (user-agent, author, the shadow-crossing ones of `AddShadowRulesOfElement`), through the same `StartStyle` and `ApplyDeclarations` the box cascade runs. `ElementCascade.Verify` compares each element's
  step-9 style with the one the box cascade recorded on `Element.CascadedStyle`; `ElementCascadeTests` does it for seven hand-written pages (inheritance and `var()`, legacy attributes, structural/state selectors, shadow trees,
  container queries, pseudo-elements, quirks mode) and, with `PEACH_STYLE_CORPUS` (the harness's `--html-only` export) and `PEACH_STYLE_ELEMENTS=<file>`, for every showcase. Nothing reads the element cascade's result yet.
- Result over the 256 showcases: 254 pages agree on every element. Compared with the logical longhands left out (the box clears them into the physical ones after the cascade; the physical ones are compared).
- Found by running it, and fixed: a `var()` read the element's custom properties, not the builder's (`StyleBuilder.BuilderNode` is the node view that reads the builder's); sibling position through that view
  (`IWrappedNode`); an SVG `a` with `href` is `:link` for an element as it was for its box; a `math` element's builder is a formula box (so `mspace width="4ch"` is a MathML length, not an HTML width).
- The two gaps the first run found are closed, and all 256 showcases agree on every element: (1) *auto directionality*: `ElementCascade` resolves each `dir=auto`/`bdi` element's first strong direction over the DOM's text
  (`BidiDirectionalityResolver.FindFirstStrongDirection(Element)`) into `Element.ResolvedDirection`, which `Element.SelectorAttribute` hands the matcher as the `dir` attribute only while
  `Element.ResolveDirectionForMatching` is on (the cascade's matching) - a script's `[dir=auto]` still sees the attribute it has; (2) the box path treated an `iframe` as `:link` (a frame is clickable, a link annotation, but not
  a hyperlink's source anchor), so the user-agent underline reached it. That was a box-path bug, fixed there (`:link` is `IsClickable and not CssBoxFrame`) rather than copied into the element path; the PDF hash of
  the showcases is the check that it moved no output.

## The flip, first stage: boxes take their step-9 style from the element cascade (switchable)

- `DomParser.UseElementCascade` (an `AsyncLocal<bool?>`, default `PEACH_ELEMENT_CASCADE=1` from the environment, off otherwise) makes the box cascade take the style of an element's box from `ElementCascade` instead of
  matching and applying declarations itself: `AdoptElementStyle` gives the box the element's step-9 `ComputedStyle`, its logical-property declarations (`StyleCarrier.AdoptLogicalState`), the three "declared on this element"
  flags the settle-after steps read (line-height, font-size, math-depth), `UsesSiblingPosition`, the stateful-candidate flags, and creates the pseudo-element boxes the element's match named; then `FinishStyle` runs on the box
  as before. Pseudo-element boxes, text and anonymous boxes, a document with a running animation, and any box whose element is not in the container's own document keep the box path (`ElementCascade.CanStyle`).
- With the switch on, all five suites pass (Engine 20955, PeachBrackets 2139, Scripting 754, PeachPDF 2275): the whole engine suite is the test of the equivalence. Found by running it:
  - what a host changed on an element (`AttributeOverrides`) is written onto the box's tag in the box tree; the element cascade reads it through `Element.MatchingOverrides` (and `ElementStates` now reads attributes
    through `SelectorAttribute`), or `:checked`/class restyles saw the old attributes;
  - the `html` element inherits from the style of the document (a root builder with every property initial), as the `<html>` box does from the anonymous box above it, or `html { font-size: 200% }` (the host's font scale) was
    resolved against nothing and applied twice;
  - a rule whose subject ends in a pseudo-element names it only when every compound above also matches (the indexed matcher, `MatchesChain`, and the tree matcher both); the box path got the same effect from the ancestor
    filter, which an element has none of. A bare `:before` (one colon, no compound) names nothing, as it never did;
  - HTML attribute names are ASCII case-insensitive and only ASCII (`data-Ø` is not `data-ø`): `Element.SelectorAttribute` compares so;
  - a canvas standing in for an OffscreenCanvas is laid out at its bitmap's size whatever its attributes say.
- Not yet: the caches (matched properties, siblings, inherited-only) are bypassed for elements on this path; the in-place restyle paths still run the box cascade; nothing is deleted.

## The in-place restyle paths on the element cascade (second stage of the flip)

- `CascadeApplyStyles` (the entry for one box cascaded on its own) starts an element cascade when the switch is on and the box is an element's: `ElementCascade.SeedAncestorsOf` gives the elements of the boxes above it the styles those
  boxes have (a cascade that starts mid-tree did not make them, and the box cascade inherits from the parent box as it stands). That puts `RebuildContentsAsync` (a part of the tree made again from the DOM) on the element cascade.
- Two in-place paths stay on the box cascade, on purpose, and say so where they turn the switch off: `RecascadeSubtree` (a text edit splits and joins boxes and does not change the DOM, so the DOM is not what the boxes are matched
  against - `TextEditTests` caught it) and `RecascadeForState` (the interaction restyle and the attribute-edit restyle of `ProbeUpdate` run it under a state they set on the *tags* - the attributes as they were, then as they are -
  while the element cascade matches the DOM, which already holds the new ones; `JintScriptHostTests.StyleWrites_*` caught it).
- Left for the next stage, and the reason the stored baseline and the delta loops are still there: those restyles need the state they match under to be the element's, not the tag's - the host's edits as `Element.MatchingOverrides`
  for the old state, the DOM for the new - and then the comparison is of two element styles. Until then a document with the switch on mixes the two cascades, which agree (every suite passes both ways).

## The state restyles on the element cascade (third stage of the flip)

- `DomParser.RecascadeForState(container, box, onElements, attributes)`: a restyle for a state change runs the *new* state on the element cascade (the box cascade stays for the old-state baseline runs and for the callers that
  have not opted in: the animation clock, the starting-style run, the text editor). The interaction restyle (`InteractionRestyler`), the attribute edits of `ProbeUpdate` and the style-sheet reload opt in. The element cascade matches
  the DOM, the host's attribute changes (`Element.MatchingOverrides`) and the document's interaction state (through `Document.LayoutContainer`), which is the state those restyles want; the edits a restyle is about to write to
  the tags are passed as `attributes` (merged over the host's by `MatchingOverridesOf`), since the DOM may not have them yet when a host, not a script, made the change.
- The old-state run stays on the box cascade because it needs the state the *tags* had, which only the tags still say. It is only run for a box with no stored cascade result (`CssBox.CascadeResult`: the anonymous wrappers, the
  table repeats), so for an element's box the baseline is the style it kept, and the comparison the delta loops make is of that and the element cascade's new result.
- What is not replaced: `StateDelta` and `AdoptStyleDelta` still reconcile the two final styles area by area. They are what keeps the box's own adjustments (a blockified flex item, a wrapped absolute image) when only another
  area changed, and an element-level comparison would have to re-run `BoxAdjust` for every area it touches. With the element cascade the reconcile could become "equal element style: skip the box", which is an optimization of
  what is there and not a replacement of it, and is not done.

## The old-state runs and the text editor (fourth stage of the flip)

- The old-state runs of the restyles are on the element cascade too, each under the state it needs: the interaction restyle sets `container.Interaction` to the old value (the element cascade reads it), the attribute-edit
  restyle passes the values the tags still have as `attributes` (`Element.MatchingOverrides` over the DOM, which already has the new ones), the style-sheet reload runs under the old `CssData` before `ReplaceCssData`, and the
  starting-style run reads the same static flag. What stays on the box cascade is the animation clock (its live values are keyed per box, and the element cascade declines a document with a running animation anyway).
- `HtmlContainerInt.BoxTreeEdited`: a text edit that splits, joins or wraps boxes changes the box tree and not the DOM, so from then on the DOM is not what the boxes are matched against. `RecascadeSubtree` (the editor's
  restyle) sets it, and `ElementCascade.CanStyle` answers false for the document from then on. Without it an interaction or attribute restyle of an edited document matched `:nth-child` and the sibling combinators against the
  unedited DOM. Editing the DOM with the boxes would need the editor to track which DOM text node a text box is (it does not), so that is not done.
- Run 11 (the first full run with the switch on: reftest, scripting and testharness gates, Release showcase hash) had no floor regression and a hash identical to the run before with it off.

## The element cascade is the default

- `DomParser.ElementCascadeByDefault` is on unless the environment says `PEACH_ELEMENT_CASCADE=0`; `DomParser.UseElementCascade` (an `AsyncLocal<bool?>`) still overrides it per call, which the paths that match boxes (the text editor's `RecascadeSubtree`) use.
  Run 12 (the gates and the Release showcase hash with the switch on, on the commit that moved the old-state runs) had no floor regression and a hash identical to the run with it off; all four suites pass with it on and with it off.
- Still on the box cascade: pseudo-element, text and anonymous boxes (they have no element), a document with a running animation, a document whose boxes a text edit changed, an element not of the container's own document, and the
  box paths' caches (matched properties, siblings, inherited-only), which only the box cascade uses. Nothing is deleted: that comes when the caches are measured against the element cascade and the text editor edits the DOM.
