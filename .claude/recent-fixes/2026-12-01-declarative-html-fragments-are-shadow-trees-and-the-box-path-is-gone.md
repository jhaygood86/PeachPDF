# HTML fragments of declarative pages are shadow trees; the builders' own-style path is gone (Stage 4, S3 and S4)

Follows [S2](2026-12-01-declarative-pages-styled-from-their-dom.md). A page's boxes are the ones the builders made, styled from the elements of the DOM kept beside them; this note is about the HTML fragments (`IContainer.Html`) and what that let go.

## How a fragment is made now

`DocumentNode.AppendHtmlFragment` makes the wrapper block as before (`display: block`, an element of the page's DOM) and makes it the **host**: `AttachShadow` (open, manual slot assignment), `shadow.SetHtmlUnsafe(html)`, and for each `<slot>` of that tree, in order, a child of the host (`AppendBlock`) that the caller's callback builds into; if it says it built something the slot is assigned that child (`slot.Assign`), otherwise the child is removed and the slot keeps its fallback. A slot in the fallback of one that was filled is skipped. The base sheet is the one given (or the defaults), cloned, with `slot { -peachpdf-pdf-tag-type: none }` added: a slot is no structure element.

At load (`DomParser.ApplyDeclarativeDom`, now async): `LayoutTreeBuilder.BuildShadow` makes the shadow tree's boxes into the host's box (the host keeps the boxes of its light children, which `Flatten` puts in the slots; `element.PrimaryBox` finds them), each tree's sheets are collected (`CascadeParseStyles` with no container, as before: no `<link>` is loaded), fonts registered, `ShadowTrees.Flatten`, then the page walk styles the page's own elements declaratively and, at a host, hands each child box to the HTML cascade (`CascadeApplyStyles` with the page's element cascade active, so a light child is styled by the page's rules and a shadow element by its tree's, with the user-agent sheet). Then `EnsureListItemMarkers` and `ApplyFirstLetterPseudoElements` over the host, and after the page's bidi and `display: contents` splice, `RunCorrectionPasses(host)`. `ElementCascade.Declarative` is per element (`TreeScopeOf(element) is null`): the page is declarative, a shadow tree is HTML.

The four points of the plan, as found: (a) the host **does** have a box (the wrapper block, as before), so box shape is the same; the slot is `display: contents` and is no box, which only shows in a tagged PDF; (b) the user-agent sheet is per tree scope as above; (c) `:host`/`::slotted` in a fragment now mean what they do in HTML; (d) markers, first-letter and fonts run per host. The shadow root is `Open`, not closed: `ElementCascade.FlatParent` finds a slotted node's parent through the public `AssignedSlot`, which is null for a closed root, and nothing can reach the DOM.

## Two engine fixes the fragments needed

- A shadow tree's own sheet did not reach `::before`/`::after`/`::marker` (`ShadowStyleMatching.TreeScopeOf` said null for a pseudo-element, and the pseudo boxes had no `TreeScope`); the old fragment path matched boxes against the fragment's sheet, so its `li::before` worked and the new one lost it. Fixed for every shadow tree (migration note). **Not run against the WPT gates** (none are run here): it can only make a shadow-tree rule that named a pseudo-element apply.
- Links to an `id` in a fragment: `DomUtils.GetBoxById` looks in one tree scope; a declarative page (`HtmlContainerInt.IsDeclarativePage`) now falls back to any scope, because a page's links led into fragments before they were shadow trees (`Declarative_HtmlFragmentWithAContentsElement_KeepsItAddressable` caught it).

## What was found by running it (against the box path, before it was deleted)

All 11 showcases and the 8 pages of `DeclarativeOutputPinFeatureTests` (a fragment with its own styles, lists, a table, `::before`, `::first-letter`, `details`, an absolute box, RTL, slots filled/skipped/nested/duplicated, a fragment in a flex row and a table cell, all with a tagged PDF) gave identical content streams, structure trees and box dumps, except:
- the holder a slot is filled with is a `div` element where it was an anonymous box (box dump of the stylesheet showcase: `CssBox -` is `CssBox div`, plus `-peachpdf-pdf-tag-type: none` so it is no structure element, and the two resolved `currentcolor` colors) - the only golden change (`declarative_stylesheet_and_html.style.txt`, and one word of its geometry file);
- tagged PDFs: an unfilled slot is no `Span` any more, and content filling a slot between two blocks of a fragment is in an anonymous block, so a `/P` (the box path left it loose among blocks);
- the box path crashed (`NullReferenceException` in `Set_FontSize`) on a fragment style with `font-size` or a heading, because it cascaded with no container; the shadow tree works (`AFragmentMayDeclareFontSizesAndUseHeadings`).

## S4: what was deleted

`GenerateFragmentCssTree`, `ApplyDeclarativeStylesheet`/`ToBox` (and the `skipPropertyNames` parameter threaded through `AssignCssBlock`s for them), `CssBox.IsFragmentStyled`, `CssBox.BuilderSetProperties`, `CssPropertyFactory.DisplayContentsShells` and the shell handoff, `ResolvePendingAutoDirections`, the box-path branch of `SetDeclarativeRoot` (its `dom` is required), `HtmlDocument.DeclarativeFromDom` and `PEACH_DECLARATIVE_DOM`. The A/B switch is gone because the box path cannot exist without the fragment code it needed, and nothing depends on it; the oracle the A/B tests were is now `Declarative/BoxDumps/pins.txt` (a hash of every declarative page's box dump, which no font decides, and of its PDF, compared with `PEACH_PIN_BOX_GEOMETRY=1`; `PEACH_UPDATE_BOX_DUMPS=1` records them) beside the box-dump goldens. The pins were recorded after the last comparison with the box path, which passed.

## Left

`DocumentNode.Children` of a host holds only what a caller put into the slots until the page is loaded. The builders' boxes are still the boxes (Stage 5 is the box cascade; a box tree made from the DOM would let a page's nodes be elements only). Not measured: diff coverage, net11.0 tests, Release.
