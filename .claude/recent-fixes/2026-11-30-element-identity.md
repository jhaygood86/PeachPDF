# Element identity, first half: a page keeps its DOM, one index finds boxes, a handle is the element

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

## Not done, and why (steps 5-9 of the plan)

- **XML documents and the script-host fallback (`HtmlParser.ParseDocument(..., scripting: true)`) still have no DOM**: their boxes
  come from `XhtmlParser`/the box parser, so `HtmlTag.Node` is null and every state that is keyed by ordinal (`InteractionState`,
  attribute and form overrides, `TextAreaScroll`, `RememberedAutoSizes`, `RelevantAutoOrdinals`, scroll carry, `AnimationClock`,
  transition snapshots, `ContainerQuerySizes`, accessibility ids `e<ordinal>`) cannot move to `Element` keys until those paths build
  a DOM too (`DomFromBoxes`, or parsing XML into the DOM and building the boxes from it). Moving the state first would leave two
  keys per state for the same element, which is worse than the one that works. That is the next step; it is the same retain-and-reuse
  shape as the markup path, but XML fidelity (entities, namespaces, single-tag rules) has to be proven against the corpus.
- `SourceOrdinal`, `NumberElements` and the ordinal shifting of in-place content updates stay.
- Nothing measured for memory: retaining the DOM next to the boxes is a deliberate cost for a markup page.

## Verified (net10.0, Debug)

`PeachBrackets.Tests` 2139, `PeachBrackets.Engine.Tests` 20920, `PeachBrackets.Scripting.Tests` 753, `PeachPDF.Tests` 2275, all passing.
The showcase hashes were **not** compared: the harness aborts in Debug on a font subsetting `Debug.Assert` (`Length != 0` in
`TableDirectoryEntry.Write`) in a showcase unrelated to this change, and a Release build was not allowed for this work.
