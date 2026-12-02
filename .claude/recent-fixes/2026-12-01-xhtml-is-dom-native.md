# An XHTML document is a DOM like any other page: no box parser, no mirror DOM

**Design.** `XhtmlDomParser.ParseDocument` (`Html/Core/Parse/DomParsing/`) reads an XHTML source with the same `XmlReader` settings `XhtmlParser` used (DTD parse, `XhtmlEntityResolver`,
`WithExternalSubset`, `MaxCharactersFromEntities`, BOM stripped) and makes a `PeachBrackets.Dom.Document` (`application/xhtml+xml`, `IsHtml`, mode `NoQuirks`) instead of boxes.
`LayoutTreeBuilder` has an XML mode (`LayoutTreeOptions.Xml`) that makes the boxes from it. `DomParser.GenerateCssTree` builds an XHTML page like a markup page (`MarkupDocumentFor` /
`RetainMarkupDocument` + `LayoutTreeBuilder.Build`), so its boxes get `Document.LayoutContainer` and cascade on their elements, and a reload makes its boxes from the same elements.
`PeachBrackets.Dom.DomParser.ParseXml` (the script `DOMParser`) is untouched: it keeps comments and processing instructions and ignores the DTD, the layout's parser must not.

What `XhtmlDomParser` does that `ParseXml` does not: HTML names are lowercased (the engine compares them ordinally in places), SVG and MathML names keep their case; an element in the
HTML namespace named `svg`/`math` is made in the SVG/MathML namespace and what is inside it (when it did not declare an `xmlns` of its own) takes that namespace, so the
"author left off the xmlns" page still renders inline SVG with `linearGradient`/`viewBox` matched exactly; `foreignObject`, an HTML `annotation-xml` and MathML tokens take HTML back (the same
flag `CssBox.IsWithinForeignContent` keeps, computed in the parser because it decides the case of the names below it); comments, processing instructions and text outside the root are
dropped; CDATA and white space are text, adjacent runs one node; a `<template>`'s children go in its content (the standard's XML rule; the builder lays them out as before); the first of
two attributes of one name wins (`ID` and `id` on an HTML element are one); `xlink:`/`xml:` attributes get the conventional prefixes whatever prefix the author bound; a malformed document,
a root that is not `html`, and depth past `MaxElementDepth` throw `HtmlRenderException` as before. The doctype is kept as a node (the injected entity-list address is hidden).

XML mode of the builder: tag name is the local name for HTML/SVG/MathML and the qualified name for any other namespace; `CssBox.CreateBox` (which picks the box class by name alone) is
used only for elements of the HTML namespace and the `svg`/`math` that start foreign content, anything else is a plain `new CssBox` (a foreign `<img>` is not an image); `xml:lang` is the
box's `lang` when there is none (the box attribute map is a copy, the DOM is not changed). The cascade reads the same fallback from `Element.SelectorAttribute("lang")` in an
`application/xhtml+xml` document, so `:lang()` and the inherited language work on elements without a synthetic attribute.

## Step 2A: `HtmlTag.IsSingle` is gone

Nothing in layout, paint or the cascade read it (grep): the parsers' `Pop` decision uses the `StartTag` record's own field, the editor copied it from tag to tag. The constructor lost the
parameter (about 50 test call sites were mechanical). The two test serializers that skipped children of a single tag now ask `HtmlUtils.IsSingleTag`.

## Found by running it

- **The differential test is the gate.** `XhtmlDomParserDifferentialTests` builds boxes with `XhtmlParser` (the reference) and with `XhtmlDomParser` + `LayoutTreeBuilder` and compares a
  full dump (class, tag, attributes in order, text, `ForeignText`, foreign flag; `BoxTreeDump`) for 60 hand-written fixtures (one per difference above, entities, errors with their message) and
  for **every `.xht`/`.xhtml` of a web-platform-tests checkout** (13524 files, local only, skipped when there is no checkout; `PEACH_WPT_DIR` overrides the path). It then compares laid-out
  geometry (fixtures; every 60th WPT file, `PEACH_XHTML_STEP=n` for more) with the box cascade on both sides (exact), and with the element cascade on the DOM side.
- **The first WPT sweep found three things the hand-written fixtures did not**: a `<template>` in XML has children in `Element.Content` (the builder reads `Content ?? element`, so putting
  them on the element laid nothing out); a no-namespace `<svg>` is almost always an XHTML-namespace `<svg>` (the document's default `xmlns` is inherited), so "no namespace" is
  `NamespaceURI` empty **or** inherited, and an element that declares `xmlns="...xhtml"` itself (an `<img>` inside `<mtd>`, `mathml/crashtests/mozilla/347355-1-inner.xhtml`) is HTML.
- **Differences left, on purpose:** (1) an HTML-replaced name written inside an inline SVG with no `xmlns` of its own (`<svg><img/></svg>`) is an SVG-namespace element and a plain box (the
  reference made a `CssBoxImage` inside the SVG subtree, which the SVG builder ignores anyway); (2) an element in a namespace of its own is styled by its local name once the element cascade
  styles it (`<x:input>` gets the `input` UA rules: a type selector with no namespace matches any namespace, as in a browser; the box that carried `x:input` matched nothing);
  (3) em margins on an element that sets `font` in the same rule resolve against its own font in the element cascade (`css/CSS2/bidi-009.xht`: the box cascade used the parent's) - the
  only one of 4508 sampled WPT files whose layout changes with the element cascade.
- **Scripts of an XHTML page run over the XHTML DOM** (`RunScriptsAsync`): a script that leaves the page as it was keeps its elements as the layout's (the page's DOM is retained as
  the markup DOM), where the HTML-parsed script DOM used to be bound to the box parser's boxes by shape. A page the scripts changed was already built from the live DOM; it is no
  longer flipped to HTML syntax (`AdoptTree`), so it keeps the XML naming. Scripts that read a `.xhtml` page now see the XHTML tree (CDATA'd scripts, self-closed `<script/>`).

## Step 2C: the scripted page's fallback is built from the DOM the scripts ran over

A page whose scripts left it as it was (`document.Version == 0`) used to be parsed a second time by the box parser (`HtmlParser.ParseDocument(..., scripting: true)`) and bound to the script DOM by
shape. `RunScriptsAsync` now retains that DOM (`RetainMarkupDocument`) and `GenerateCssTree` builds the boxes from it (`KeepTokenText: true`, `Scripted: true`), exactly as a markup page.
`ScriptedDomDifferentialTests` compares the two for 9 hand-written pages and for 11018 `.html` pages of the dom/html/shadow-dom/domparsing/mathml/... directories of a WPT checkout
(`PEACH_WPT_SWEEP=1`, local only): identical once three things the two parsers legitimately say differently are set aside (`BoxTreeDump` relaxed mode): a run of raw text the tokenizer
cut in two is two boxes in the box parser and one node in the DOM; the box parser kept an HTML attribute name's case (`data-F2`), the DOM has the standard's lowercase; and inside a
`<template>` only the box parser attached a declarative shadow root (the content is not displayed). `Scripted: true` and `false` gave the same sweep, so the plan's setting is used (script-made
adopted style sheets and not laying out template content come along).

## Step 2D: what was deleted

`ElementBinder` (the mirror DOM and `MakeText`/`BindText`), `HtmlContainerInt.BindParsedElements`, `_binder`, `_scriptedDocument`, `XhtmlParser` and its `XhtmlWithBoxParser` switch, the
`AdoptTree` flip of an XML document to HTML syntax (a live XHTML DOM is built with the XML mode: `LoadTreeAsync`/`BuildContents*` pass `Xml = DocumentSyntax == Xml`). The reference test
(`XhtmlDomParserDifferentialTests`) went with the reference; `XhtmlParserTests` now parse through the DOM, and `XhtmlElementCascadeTests` keeps the part that is still a live oracle (the same
pages laid out with the element cascade and with the box cascade, on fixtures and a sample of WPT files; the second oracle goes with the box cascade).

**Not deleted: the `Node is null` fallbacks of `TextEditor.IsLinkedToDom`.** A box with no node is not only the binder's: declarative pages, HTML fragments (`GenerateFragmentCssTree`) and the
formula a LaTeX source was rewritten to (`TexMathRewriter` works on boxes) have none, and a refusal there would stop editing text in them. They go with Stage 4.
