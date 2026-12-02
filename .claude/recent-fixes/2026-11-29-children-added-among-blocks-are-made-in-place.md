# Children a script adds among a block's blocks are made in place

Found by timing the real page (arstechnica, Release): each time a script added one element to `<body>` the whole page (about 2,500 elements) was made again from the DOM, 250-700 ms of cascade each, five times per load. The commonest changes were an element appended to `body`, a consent overlay **prepended** to it, and a script inserted **before the first script** in `head`.

## What changed

`HtmlDocument.TryInsert` (called from `RebuildContentsAsync` before the full remake) handles **one contiguous run of new element children anywhere among the block-level element children a block already has**: it builds, numbers and cascades only the new boxes (`DomParser.InsertContents`), puts them in their place before cascading (so a rule that looks at the siblings before an element reads them), runs the correction passes over the new boxes alone (the owner holds only them while they run, so the old boxes are never run through a pass twice), and shifts the source ordinals after the run. Anything else returns null and the whole block is made again as before: text in the run, an old child that is inline, a pseudo-element or a shell, a new box that is inline, a list item, a shell or holds a shadow tree, a numbering that disagrees with the DOM's.

What keeps the boxes there are as they were is **which rules can reach them**, in `SiblingPositionRules` (one for the end of the siblings, `:last-child`, `:only-*`, `:nth-last-*`; one for the front, `:first-*`, `:nth-child`, `:nth-of-type`, and the `+`/`~` combinators): each rule is filed under what its compound starts with (a tag, `.class` or `#id`, escapes undone), and an insert is refused only when one of the block's own children has that name. A compound that names nothing is filed under what has to be above it (`.post-content blockquote :nth-last-child(1)`, the user agent's `math semantics > :not(:first-child)`), and refused only when the block is inside something that matches that.

## Traps

- **Escapes in names.** The first key reader stopped at a backslash, so `.last\:mb-0:last-child` was keyed `.last`, which no element has: a rule that could match was reported as unable to. `CssData.TryReadNamingKey` undoes escapes and gives up on hex escapes; the `:has()` keys use it too (they had the same flaw).
- **Old children are not all elements.** The load puts a block around a block-level image or graphic (`IsReplacedBlockWrapper`, no tag), leaves white space text boxes in a `head`, and numbers the elements of an inline graphic that it then drops. The check accepts the wrapper as its element, ignores the white space, and counts by the DOM (`CountElements`: the element, its shadow tree, its children), and refuses unless each old child's number is what that count gives.
- **A place for the boxes before the cascade.** `Place` puts the new boxes among the old ones before they are styled; styling them with the old ones out of the way gave `:first-child` to a box that is not first.

## Evidence

- 22 cases compare every rectangle after the insert with a fresh load of the final markup (start, middle, end; floats, absolute boxes, counters, display none, an image, sibling combinators; rules that can and cannot reach; beside a wrapped image, an SVG and a shadow host), and check through the `probe.insert` activity that the fast path was taken where it should be.
- arstechnica (Release): the updates 2.2-3.8 s to 1.4-2.0 s, load about 15 s to about 12.5 s. All 267 showcases byte-identical.
