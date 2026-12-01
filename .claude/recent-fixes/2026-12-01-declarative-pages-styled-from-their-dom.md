# Declarative pages are styled from their DOM (Stage 4, S2)

The follow-up to [the S1 note](2026-12-01-declarative-pages-kept-as-a-dom-beside-their-boxes.md): the DOM path is now the production path of `HtmlDocument.CreateAsync`; `PEACH_DECLARATIVE_DOM=0` keeps the builders' own style for one release (`HtmlDocument.DeclarativeFromDom`, an AsyncLocal for tests, null = the environment's default).

## The load-bearing change: the boxes the builders made are the boxes that lay out

S1 made new boxes with `LayoutTreeBuilder` and compared them with the builders'. For S2 that was tried first (`DocumentNode.Box` made lazy, resolving to the box made from the node's element once the page is loaded) and it did **not** carry the tests: 117 sites in the declarative tests capture a `CssBox` inside a builder callback (`item1 = cb.Node.Box;`) and assert on it after layout, and a captured box cannot be redirected. 73 of them failed. Rather than rewrite them, the DOM **styles the existing boxes**: `SetDeclarativeRoot(..., dom)` links each box and its element (`element.PrimaryBox`, `HtmlTag.Node`), runs the declarative `ElementCascade` over the page's elements and has each box `AdoptComputedStyle` what its element computed to (`DomParser.ApplyDeclarativeDom`, in `DomParser.Declarative.cs`), then the same tail as before. The `LayoutTreeBuilder` option and the lone-text absorption of S1 were dropped: the builders' box already holds its own text, so the structure tree is unchanged by construction. This is also the direction of Stage 5 (a box's style comes from its element); HTML fragments (S3) and a box tree made from the DOM would bring `LayoutTreeBuilder` back.

What each piece became:
- Non-style state (section ids, section page counters, image content) is simply on the builders' box. Only auto direction needs the DOM: `LinkBoxes` scans the box's text and writes `direction` into the element's style before the cascade, as `ResolvePendingAutoDirections` wrote it on the box.
- State that **is** style (the bookmark's `bookmark-level`/`bookmark-label`) is replayed on the box after the cascade (`DomBinding.AfterCascade`); a list item's marker is re-inherited from its item and its content resolved again there too.
- The boxes of an HTML fragment (and what its slots are filled with) have no element in the page's DOM (`IsPageElementBox` tells them apart: a fragment's boxes have elements of the fragment's own document), so they keep the style they have, and the document style sheet is matched against the slot-filled ones by the old box matching (`ApplyDeclarativeStylesheet(..., alreadyStyled)`). This is the S3 seam.
- `DeclarativeDom.IsOneDeclaration`: a `SetStyle` value is written into the `style` text only if `CssPropertyRegistry.SupportsDeclaration` accepts it or, for what the registry cannot judge (custom properties, `var()`, CSS-wide keywords, an unknown property), if it has no `;`, `{` or `}` outside quotes. `red; background-color: blue` is dropped as before. Without this the text join turned one value into two declarations.

## What the box-dump goldens changed by (all 11 `*.style.txt`; the 11 `*.geometry.txt` did not change at all)

Recorded again on purpose and read line by line (1508 lines added, 32 removed):
- **The inheritance fix**, in `declarative_stylesheet_and_html` only: the title's text gains `color: rgb(44, 62, 80)` (and its outline and column-rule colors).
- `outline-color` and `column-rule-color` are computed to the box's color (`black`, or the box's own color where one is set: 724 boxes each, plus `rgb(85, 85, 85)` twice and the title's): `ApplyCurrentColor` runs in `FinishInheritedStyle` for the element cascade, and the builders' boxes never had it without a style sheet.
- `table-layout: fixed` on 19 boxes below a declarative table that were made before the table's property was set (the pre-existing whole-area inheritance quirk, now independent of timing).
- Percentage widths through a 32-bit float: `9.090909090909092%` is `9.090909%`, `18.181818181818183%` is `18.181818%`, `45.45454545454545%` is `45.454544%` (invoice, merge and api table columns).
- The `full-sha256` line of each page.

Nothing else: no box appeared, disappeared or changed type, every text is the same, no geometry moved, and the PDF content streams of all the showcases are identical to the previous path's except the stylesheet showcase's title color.

## Tests

`DeclarativeDomEquivalenceTests` (17: 10 showcases, the stylesheet showcase with a non-inherited rule, the inheritance difference, 5 feature pages) compares the DOM path with the builders' own style (`fromDom: false`): content stream per PDF page, structure tree, and style dump (the comparable form leaves out the three mechanical differences above and a marker's inherited `list-style-*`). `DeclarativeDomMirrorTests` pins what a builder call leaves in the DOM. The box-dump tests pin the DOM path explicitly, so `PEACH_DECLARATIVE_DOM=0` does not change them. See the [migration note](../migration-notes/2026-12-01-declarative-stylesheet-inherits-into-text.md) for what a document author sees.
