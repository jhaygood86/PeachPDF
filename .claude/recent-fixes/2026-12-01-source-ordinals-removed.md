# Source ordinals removed: an element is named by itself, the twin is a copy, an accessibility id numbers by document order

**Landed on `feat/ordinals` (from `feat/dom-tree`, nothing pushed).** `HtmlTag.SourceOrdinal`, `DomParser.NumberElements`, `CssBoxMath.NumberSourceElements`, `ShiftOrdinals*`,
`FirstOrdinalAfter` and `HtmlContainerInt.OrdinalAttributeOverrides` are gone. None was in a `PublicApi.txt` (`HtmlTag` is internal).

## What changed

- **Characterization first** (`PeachBrackets.Tests/AccessibilityIdCharacterizationTests`): the exact ids of five pages (nested with script/comments, table + form, details/svg/math/generated content,
  declarative shadow tree with `display: contents`, plain paragraphs). They pass before and after.
- **The disclosure twin is a copy of the live DOM.** `Html/Core/Parse/DocumentCopy.cs` copies a document's trees (shadow roots whether or not clonable, template content, no form state: what a
  fresh parse makes). `HtmlDocument.TwinAsync` seeds the twin's container with it (`RetainMarkupDocument`), so nothing is parsed, and the host's changes plus the disclosure's own `open`
  override are keyed by the twin's elements (`AttributeOverrides`, the same field a restyle uses). Elements are paired live-to-twin by `ElementPairing.Pair` (a walk of both
  documents together). A page whose boxes another parser makes (scripts, XML) is still loaded from its source; the pairing is then done once the twin has a DOM
  (`HtmlContainerInt.AttributeOverridesResolver`). `PageDisclosure.TwinKey` is an internal object (the all-closed sentinel or the open leaf's element); one twin at a time is kept.
- **The in-place content rebuild places by position.** `ProbeContent` no longer numbers what it makes or shifts what follows; `TryInsert` already placed by the box list and the DOM children. The two
  guards that compared ordinals with DOM element counts were bookkeeping for the numbers and went with them; the check that the new boxes stand for as many elements as the DOM run has
  stays (`DomParser.CountElementBoxes`).
- **Accessibility ids** keep the public format `e<number>`. The number is the element's index among the elements of its document in document order (an element, its shadow tree, its light
  children; template content after the template), counted by one walk cached per container and redone when `Document.Version` changed, taken the first time the element is asked for
  and kept after. Collision: a number already in use takes the highest number given plus one. A tag with no element is `n<k>`. Unchanged pages have the same ids as before (the golden test).
- The layout signature text of `VerifySharedStyles` no longer carries a number; the box's place in the list says which box it is.

## Traps and behavior differences

- A twin of a page whose text was edited in place now shows the edit (it was a parse of the source, which ignored it). Unedited pages are byte-identical (disclosure goldens and lifetime tests).
- A markup page's twin is cascaded on elements with the host's overrides, as the page is after a restyle; the old twin used the box cascade.
- Dropping the ordinal guards in `TryInsert` can make an insert out of what was a full rebuild of the block when the numbering had drifted; the full rebuild is the same content by design.
- Elements after a `template` in a non-scripted page are counted with the template's content (the load lays it out); a scripted page does not lay it out, so ids there can differ from the old numbering only after a template.

## Evidence

Debug, net10.0: `PeachBrackets.Tests` 2155, `PeachBrackets.Engine.Tests` 20994, `PeachBrackets.Scripting.Tests` 754, `PeachPDF.Tests` 2275 (9 skipped, Linux/Apple MIME), green after each step;
`dotnet build PeachPDF.slnx -t:Rebuild`: 0 warnings, 0 errors. Not run: Release, the WPT gates, the showcase hash.
