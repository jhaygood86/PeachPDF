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
- **Keyed by `Element` now:** `InteractionState` (hover, active, focus-within, focused), the sets a restyle repaints (`StyleUpdater.DirtyRegionsFor`,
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

## Not done, and why

- `ContainerQuerySizes` still keys by `CssBox.Id`: its containers include pseudo-element and anonymous boxes that have no element, and the id counter (reset
  per parse) is deterministic, so it works; a key of `(Element?, pseudo kind)` with a box fallback is a separate change.
- `CanvasPaintings`, the scroll anchors (`ScrollAnchorAt`), `AccessibilityNode.Id` (`e<ordinal>`), the `Probe*` entry points and the script host's seams
  (`OrdinalOf`, `ElementsInOrder`, `ProbeHostAsync(.., int focusedOrdinal, ..)`) still use ordinals, as do `SourceOrdinal`, `NumberElements` and the ordinal
  shifting of in-place content updates (which the retained state no longer depends on).
- Nothing measured for memory: the DOM is kept next to the boxes on every path, a deliberate cost.

## Verified (net10.0, Debug)

`PeachBrackets.Tests` 2139, `PeachBrackets.Engine.Tests` 20921, `PeachBrackets.Scripting.Tests` 754, `PeachPDF.Tests` 2275, all passing.
The showcase hashes were **not** compared: the harness aborts in Debug on a font subsetting `Debug.Assert` (`Length != 0` in
`TableDirectoryEntry.Write`) in a showcase unrelated to this change, and a Release build was not allowed for this work.
