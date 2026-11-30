# Element identity: a page keeps its DOM, one index finds boxes, a handle is the element, the state is keyed by element

**Landed on `feat/element-identity` (branched from `feat/dom-tree`, nothing pushed).** A markup page without scripts was parsed into
a DOM, its boxes were made, and the DOM was thrown away; every reload (a restyle, a container query pass, a content-visibility pass)
parsed the markup again, so no `Element` outlived a reload and everything a page keeps about an element was keyed by its ordinal.

## What changed

- `HtmlContainerInt` keeps the DOM a markup load parsed (`MarkupDocumentFor`/`RetainMarkupDocument`, keyed by the markup string,
  dropped when other markup is loaded). `ReparseAsync` makes the boxes from the same elements. It also skips the parse, so reloads
  are cheaper. `LayoutTreeBuilder` now sets `Element.PrimaryBox` on every build (was `??=`, which kept a box of an older tree).
- `Html/Core/ElementIndex.cs` is the one table of boxes by element or by place in the source (`BoxOf`, `BoxOfOrdinal`),
  replacing `_ordinalBoxes`/`_elementBoxes` and the four-line reset that sat at five places (`Invalidate()`).
- `DocumentElement` holds its element: `Equals`/`GetHashCode` are the element's (a handle from before a restyle equals one from after),
  and `Box` resolves to the element's box in the tree the document has now when the tree was replaced. Handles made by the animation
  clock keep the box they were made from (no owner). `LiveBoxOf` finds the box by element first, by ordinal when the box has none.
- Tests: `PeachBrackets.Tests/ElementIdentityTests.cs` pins what a page keeps across a restyle (hover, focus, form value, scroll position,
  accessibility ids, split inline bounds, handle equality); `PeachBrackets.Engine.Tests/Html/Core/ElementIdentityTests.cs` pins that a
  reload uses the same elements and that other markup does not.

## Later steps on the same branch

- **XHTML pages and the scripted page's fallback parse now have elements too** (`Html/Core/Parse/ElementBinder.cs`). Their boxes still come from
  `XhtmlParser`/the box parser, unchanged (byte-identical by construction: an XML page's `<p></p>` and `<p/>` differ in `HtmlTag.IsSingle`, which a
  DOM cannot say, so building their boxes from a DOM would have changed output). Instead the binder makes a DOM mirror of the parsed boxes once and, on a
  reload of the same markup, walks the new boxes and the kept elements in the same order and binds them (a count or name mismatch starts the mirror
  again). `HtmlTag.Node` is now set for every box of a loaded document that stands for an element; boxes of fragments and declarative pages still lack it.
- **Keyed by `Element` now (steps 5-8):** `InteractionState` (hover, active, focus-within, focused), the sets a restyle repaints (`StyleUpdater.DirtyRegionsFor`,
  `InteractionRestyler`), `_restyleElements`, the host's attribute and form overrides (`_attributeChanges`, `_formChanges`, `_chosenFiles`,
  `HtmlContainerInt.AttributeOverrides`), `TextAreaScroll`, the edited field (`FormEditSession.Element`), `RememberedAutoSizes`,
  `RelevantAutoElements`, the scroll carried over a reload, `AnimationClock`'s carried tracks and transitions, and the style snapshots transitions start from.
  A change that inserts or removes elements no longer shifts the keys of these (the ordinal shift only ever had to be applied to boxes).

## Traps found by running it

- **The live script document and the shown document are two DOMs of the same page** in a keep-alive scripted page (`ScriptHostServices.Dom` is not the
  tree the displayed boxes were made from), so the element a script focused is not any box's `Node`. `SyncScriptFocusAsync` finds the shown element by the
  live element's ordinal (`ScriptHostServices.OrdinalOf`, `BoxOfOrdinal`) and `TheElementAScriptFocused_HasTheDocumentsFocus` pins it. Do not compare the two directly.
- **A disclosure's twin is another load of the page**, with a DOM of its own, so its `open` overrides cannot be keyed by the first document's elements:
  `HtmlContainerInt.OrdinalAttributeOverrides` carries them by place in the source (`LoadWithOverridesAsync`). The ordinals remain for exactly that and for the script host's seam.
- `IsFocused(null)` must be false: comparing two null keys with `==` would focus every box without an element.

## Finishing steps (container queries, accessibility ids, anchors)

- `ContainerQuerySizes` names a size container by `ContainerKey(element, 0)`, or `ContainerKey(null, CssBox.Id)` for a box that is no element's (a pseudo-element,
  an anonymous box). The per-parse `CssBox.Id` counter (AsyncLocal, cleared by `ClearCounter`) therefore stays: it is still the key of those boxes, and the
  convergence loop still needs it to be the same on every pass.
- **Accessibility ids (public format kept, numbering rule changed):** `AccessibilityNode.Id` is still `e<number>`. The number is the element's place in the source
  the first time the element is asked for, and the container (`HtmlContainerInt.AccessibilityIdOf`/`ElementOfAccessibilityId`) keeps it for the element from then on,
  so an unchanged page has the ids it always had, and elements added or removed before an element no longer renumber it. An id that would collide with a kept one
  takes the next free number. `FocusAsync`, `GetElementOf` and `FocusedNode` go through the registry and no longer parse the id. Hosts that treat the id as opaque are
  unaffected; one that computed an id as `"e" + ordinal` of a later element would now be wrong.
- `ScrollAnchorAt`/`KeepViewportOver` and the text-run keys `RunKeys` (selection, highlights carried over a reload) are keyed by element.

## One document for the scripts and the layout

The two DOMs of a scripted page were one only when the scripts changed the page (`AdoptTree(dom)`); for a page they left as it was, the shown boxes came from the box
parser and the ordinal numbered the same elements in both. Now `RunScriptsAsync` keeps the DOM the scripts ran over (`_scriptedDocument`) when `Version == 0`, and
`BindParsedElements` seeds the `ElementBinder` with its elements: the boxes the box parser makes (unchanged, so output is byte-identical) are bound, in order, to the
elements the scripts hold, and the binder falls back to a mirror of its own only if the shape or the names differ. Every consumer then reads `tag.Node`:
`SyncScriptFocusAsync`, the target of `DispatchScriptInputAsync`, `BoxReport.Element`, the probe's `ProbeBounds/Boxes/RenderAsync/TextRects/CaretAt/ComputedValue`,
`CanvasPaintings`, the media position callback and `ProbeHostAsync`/`ApplyProbeFocusAsync`. `ScriptHostServices.OrdinalOf` and `ElementsInOrder` (public) are gone, and
`BoxOfOrdinal`/`ElementIndex.BoxOfOrdinal` with them. Only a page whose scripts changed nothing relies on the order match; a page they changed is built from the DOM itself.

## Not done, and why

- **`SourceOrdinal`, `NumberElements` and the ordinal shifting stay.** What still reads them: the in-place content rebuild in `HtmlDocument.ProbeContent`
  (`RebuildContentsAsync(ordinal, ...)`, `TryInsert`, `ShiftOrdinals`, `FirstOrdinalAfter` and `DomParser.RebuildContentsAsync(.., ordinal + 1)` number the boxes
  they make so a placement can be found among the numbers of what follows); the disclosure twin (`OrdinalAttributeOverrides` and the `PlaceBoxes` table, a third DOM);
  the first-seen number of an accessibility id (`AccessibilityIdOf(element, ordinal)`, which keeps ids of an unchanged page as they were); and the layout signature text of
  `VerifySharedStyles`. Deleting them means re-deriving the placement in the rebuild from elements (an element's position among its parent's children), which is a rewrite of
  that path and of its ~2000 tests' expectations of numbering, not a re-keying; and choosing a numbering for accessibility ids that does not read the source position.
- `ContainerQuerySizes` keys a box that is no element's by `CssBox.Id`, so the per-parse counter stays.
- `StructureNode` stays keyed by box (an element with several boxes is tagged once per box; by element would merge them and change tagged-PDF output).
- Nothing measured for memory: the DOM is kept next to the boxes on every path, a deliberate cost.

## Risks for the scripted WPT gates (reftest/scripting floors)

- Output of a page is unchanged by construction (the boxes are made by the same parsers); what changed is which `Element` a box names. A page whose scripts changed nothing is bound
  to the live DOM by order: if the box parser and the DOM parser disagree on the shape (an implied element one makes and the other does not), the binder falls back to its own mirror and
  the page's script-held elements then no longer name its boxes, so a canvas picture, a layout read or a focus would be missed. A page the scripts changed is built from the DOM as before.
- `CanvasPaintings` is now looked up by `HtmlTag.Node`: a canvas whose box is not bound (a mismatch as above) is drawn blank instead of from a neighbor's ordinal.
- `GetLayoutBox` and the other reads answer null for an element that is not connected, where an ordinal < 0 was the test before (a connected element in a closed shadow tree behaves as before).

## Verified (net10.0, Debug)

`PeachBrackets.Tests` 2139, `PeachBrackets.Engine.Tests` 20921, `PeachBrackets.Scripting.Tests` 754, `PeachPDF.Tests` 2275, all passing.
The showcase hashes were **not** compared: the harness aborts in Debug on a font subsetting `Debug.Assert` (`Length != 0` in
`TableDirectoryEntry.Write`) in a showcase unrelated to this change, and a Release build was not allowed for this work.
