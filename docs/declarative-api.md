# Declarative Document-Building API

`PdfGenerator.CreateDocument` builds a PDF directly from C# — no HTML, no CSS strings — for callers who want a code-first, fluent API instead of authoring markup. It's built entirely on PeachPDF's own HTML/CSS layout engine (flexbox for rows and columns, the real table layout algorithm for tables, the same list-marker and running-header/footer machinery HTML documents use), so a value like `PdfLength.Points(12)` or `PdfColor.FromRgb(200, 0, 0)` resolves through exactly the same length/color parsing PeachPDF already uses for HTML — this is a different way to *construct* a document, not a second rendering engine. For the underlying HTML/CSS feature set this API is built on, see [HTML & CSS Support](html-css-support.md); for everyday HTML-string rendering, see [Usage Examples](usage-examples.md).

All examples assume:

```csharp
using PeachPDF;
using PeachPDF.Layout;
```

## Contents

- [Quick start](#quick-start)
- [Pages: size, margin, background](#pages-size-margin-background)
- [Containers: padding, border, background, corner radius, shadow](#containers-padding-border-background-corner-radius-shadow)
- [Size limits, opacity, stacking and direction](#size-limits-opacity-stacking-and-direction)
- [Transforms](#transforms)
- [Page flow and columns](#page-flow-and-columns)
- [Class, Id, Tag, and a document-level stylesheet](#class-id-tag-and-a-document-level-stylesheet)
- [Text and rich text](#text-and-rich-text)
- [Images](#images)
- [Barcodes](#barcodes)
- [HTML fragments and slots](#html-fragments-and-slots)
- [Hyperlinks and bookmarks](#hyperlinks-and-bookmarks)
- [Rows and columns](#rows-and-columns)
- [Tables](#tables)
- [Lists](#lists)
- [Headers, footers, and page numbers](#headers-footers-and-page-numbers)
  - [Sectioned page numbers](#sectioned-page-numbers)
  - [PDF page labels](#pdf-page-labels)
- [Merging documents](#merging-documents)
- [Adding existing PDFs](#adding-existing-pdfs)
- [Known limitations](#known-limitations)

## Quick start

```csharp
var generator = new PdfGenerator();

var document = await generator.CreateDocument(doc =>
{
    doc.Page(page =>
    {
        page.Size(PageSize.A4);
        page.Margin(20);
        page.Content(container =>
        {
            container
                .Padding(20)
                .Border(1, PdfColor.FromHex("#CCCCCC"))
                .CornerRadius(8)
                .Column(column =>
                {
                    column.Spacing(10);
                    column.Item().Text("Hello, declarative PeachPDF!");
                    column.Item().Text(t =>
                    {
                        t.Span("Bold red text").FontColor(PdfColor.Red).Bold();
                    });
                });
        });
    });
});

var stream = new MemoryStream();
document.Save(stream);
```

`doc.Page(...)` can be called more than once to append further pages, and `PdfGenerator.AddPages` adds more pages to a `PeachPdfDocument` you already have (mirroring `AddPdfPages` on the HTML side). A document built with no `PdfGenerateConfig` at all defaults to A4 with 20pt margins; pass one to `CreateDocument`/`AddPages` for PDF metadata, PDF/A conformance, tagged PDF, compression, or a custom network loader — every `PdfGenerateConfig` option that isn't specific to HTML parsing applies here too (PDF/A conformance, file attachments and [ZUGFeRD / Factur-X e-invoices](usage-examples.md#zugferd--factur-x-e-invoices) among them, set on the config exactly as for an HTML document).

## Pages: size, margin, background

```csharp
page.Size(PageSize.Letter);                       // a named page size...
page.Size(PdfLength.Millimeters(210), PdfLength.Millimeters(297)); // ...or an explicit one
page.Orientation(PageOrientation.Landscape);
page.Margin(20);                                   // all four sides
page.MarginTop(30);                                // one side at a time; also MarginBottom/Left/Right/Horizontal/Vertical
page.Background(PdfColor.White);
page.DefaultTextStyle(style => style.FontFamily("Georgia", "serif").FontSize(11));
```

Any geometry a page doesn't set falls back to the document's own `PdfGenerateConfig`, the same way an HTML document's `@page` rule falls back to it.

## Containers: padding, border, background, corner radius, shadow

`IContainer` is the one composable box used everywhere content is placed — a page's content area, a `Row`/`Column` item, a table cell. Every decorator wraps the current box and returns the new, innermost container, so they chain:

```csharp
container
    .Padding(16)
    .Border(2, PdfColor.FromRgb(30, 30, 30))
    .CornerRadius(12)
    .Background(PdfColor.FromRgb(245, 245, 245))
    .BackgroundLinearGradient(45, PdfColor.FromHex("#FFDEE9"), PdfColor.FromHex("#B5FFFC"))
    .Shadow(new PdfBoxShadow(PdfColor.FromArgb(60, 0, 0, 0), offsetX: 0, offsetY: 4, blur: 12))
    .Width(300)
    .Text("A card");
```

`BorderLinearGradient(width, angleDegrees, stops)` paints a gradient border instead of a solid one. Lengths accept a bare number (points) or an explicit unit — `PdfLength.Pixels(16)`, `PdfLength.Inches(1)`, `PdfLength.Percent(50)`, `PdfLength.Em(1.5)` — resolved through PeachPDF's own CSS length parser.

`LineHorizontal(thickness, color)`/`LineVertical(thickness, color)` place a simple rule — a solid-filled line by default, or `dashed: true` for a dashed one:

```csharp
container.LineHorizontal(1, PdfColor.FromHex("#BBBBBB"), dashed: true);
```

## Size limits, opacity, stacking and direction

```csharp
container
    .MinWidth(120).MaxWidth(PdfLength.Percent(50))     // min-width / max-width; a percentage resolves against the container
    .MinHeight(40).MaxHeight(200)                      // min-height / max-height
    .Opacity(0.6)                                      // the box and everything in it, as one group; clamped to 0..1
    .ZIndex(2)                                         // paints above (or below, if negative) its siblings without moving
    .ContentFromRightToLeft();                         // direction: rtl; ContentFromLeftToRight() or Direction(PdfTextDirection)
```

These are the CSS properties of the same names (see [HTML & CSS Support](html-css-support.md)). `ZIndex` makes a box with no `position` of its own `position: relative` with no offset, which is what lets `z-index` apply to it. `IPageDescriptor` has `ContentFromLeftToRight()`/`ContentFromRightToLeft()` for the whole page.

## Transforms

```csharp
container.Width(120).Height(60).Rotate(15).FlipHorizontal().TranslateX(10).TransformScale(0.8);
```

`Rotate(degrees)` turns the box clockwise around its center; `FlipHorizontal()`, `FlipVertical()` and `FlipOver()` mirror it around its center; `TranslateX`/`TranslateY` move it; `TransformScale`, `TransformScaleX` and `TransformScaleY` scale it around its center. Calls on one container combine in the order they are made (`transform` with the functions in call order), so `Rotate(30).TranslateX(10)` is not `TranslateX(10).Rotate(30)`.

A transform moves what is **painted**, not what is laid out: the box keeps the room it had and its neighbors do not move, as with CSS `transform`. A non-replaced `display: inline` box ignores `transform`. There is no method that swaps a box's layout width and height for a quarter turn or scales the layout itself; `Rotate(90)` and `TransformScale` turn and scale the painting only.

## Page flow and columns

```csharp
column.Item().PreventPageBreak().Column(rows => { /* keep these rows together on a page when they fit on one */ });
column.Item().PageBreak();                                  // what follows starts on a new page

container.MultiColumn(m =>
{
    m.Columns(2).Spacing(20).BalanceHeight();
    m.Content().Column(c => { /* items flow from one column into the next */ });
});

container.Columns(3).ColumnGap(16).ColumnRule(1, PdfColor.FromHex("#CCCCCC")).ColumnFill(balance: false);
```

`PreventPageBreak()` and `ShowEntire()` both set `break-inside: avoid`: the box moves to the next page when it would split and fits on a page, and still splits when it is taller than one. `PageBreak()` is a terminal that sets `break-after: page` on its container. `MultiColumn` places content in columns (`column-count`, `column-gap`, `column-fill`); inside `Content()` a `Column` stacks its items as blocks rather than as a flex column, so they continue into the next column. `Columns`, `ColumnGap`, `ColumnRule` and `ColumnFill` set the same properties on any container. A container with a definite height makes no overflow columns, a float that does not fit its column overflows it, and a float inside a table cell is not split into columns.

## Default styles

The built-in default stylesheet, the one an HTML page gets, applies to every element with a real element name: the table elements a `Table(...)` is made of (`table`, `colgroup`, `col`, `thead`, `tfoot`, `tr`, `td`), a hyperlink (`a`), and a container renamed with `Tag(...)`. So, as in HTML:

- A table has a 2px gap between cells, each cell has 1px of padding and centers its content vertically, and `Header`/`Footer` repeat on each page. A `Padding(...)` call on a cell replaces the default padding.
- A hyperlink's text is blue and underlined. A color set on the text inside the link recolors the text only; to recolor the underline too, use a rule such as `a { color: black; }`.
- `Tag("h1")` to `Tag("h6")` get a heading's size, weight and margins, add a PDF bookmark, and avoid a page break right after them. `Tag("p")` gets a paragraph's margins, and so on.

Every other container is anonymous and takes no default style. A stylesheet rule overrides the defaults, for example `table { border-spacing: 0 }` to make cells touch.

## Class, Id, Tag, and a document-level stylesheet

`Class`/`Id`/`Tag` tag a container the same way an HTML element's `class`/`id`/tag name would, so a stylesheet
attached to the whole document (`IDocumentBuilder.Stylesheet`) can target it with a real CSS selector:

```csharp
var stylesheet = await generator.ParseStyleSheet("""
    .card { border: 1px solid #ccc; }
    .card .title { font-weight: 700; }
    #hero { background: #f5f5f5; }
    """);

var document = await generator.CreateDocument(doc =>
{
    doc.Stylesheet(stylesheet);
    doc.Page(page =>
    {
        page.Content(container =>
        {
            container.Id("hero").Class("card").Column(column =>
            {
                column.Item().Class("title").Text("Card title");
            });
        });
    });
});
```

Selector matching is real and general - class, id, compound, descendant, attribute, and `:not()`/`:is()`-style
selectors all work, the same selector engine HTML rendering uses. `Tag(name)` renames a container's own internal
tag (every anonymous container defaults to a synthetic `"div"`, an image to `"img"`, a hyperlink to `"a"`, and a table's parts to their HTML names) so a
bare type selector like `li { ... }` can target it precisely - without a rename, a type/universal selector still
matches this API's own internal structure (`div`/`img`/`a`), so prefer class/id/`Tag` for predictable targeting.

An explicit builder call always outranks a plain (non-`!important`) stylesheet rule for the same property - the
same precedence an inline `style=""` attribute has over an author stylesheet - but a matching `!important` rule
still wins, matching ordinary CSS:

```csharp
// stylesheet: .card { padding: 8pt; }
container.Class("card").Padding(20);   // ends up 20pt - the explicit call wins
```

`IDocumentBuilder.Stylesheet` can be called anywhere in the document-building callback (`Page` only records its
own handler; every page's content tree, and this stylesheet's effect, are built afterward) - only the last call
is kept. `Class`/`Id`/`Tag` have no visual effect at all when no stylesheet is attached; they're a stable hook a
document can add before it needs styling.

A stylesheet's `@font-face`/`@property`/`@font-palette-values` rules take effect too - fonts register, custom
properties resolve through `var()` - with the same precedence rule extended to `@page`: a base `@page` rule's
`margin`/`size` only fills in whatever the page's own `Margin*`/`Size` call left unset, ranking between an
explicit call and the document's `PdfGenerateConfig` default. `PageName(name)` sets the CSS `page` property
(CSS 2.1 §13.2) so a document-level `@page name { ... }` rule can target this point in the flow onward:

```csharp
var stylesheet = await generator.ParseStyleSheet("@page chapter { size: landscape; }");

column.Item().PageName("chapter").Text("A landscape chapter starts here.");
```

## Stamping pages of an existing PDF

`IDocumentBuilder.OverlayFile` and `UnderlayFile` draw pages of an existing PDF over or under the document's own pages - a watermark, a "DRAFT" stamp, a letterhead, a form background:

```csharp
var document = await generator.CreateDocument(doc =>
{
    // The letterhead sits behind every page's own content.
    doc.UnderlayFile(layer => layer.File("letterhead.pdf").SourcePages("1").RepeatSourcePages("1"));

    // A stamp on the last page only.
    doc.OverlayFile(layer => layer.File(stampBytes).TargetPages("z"));

    doc.Page(page => page.Content(container => container.Text("...")));
});
```

`File` takes a path, the bytes of a PDF, or a stream. Page numbers are one-based and a range is a comma-separated list of pages and spans - `"1"`, `"1-3,5"`, `"2-z"` - where `z` is the last page and a backwards span (`"z-1"`) runs backwards.

- `TargetPages` names the pages of the finished document that receive the layer (every page when unset). It is read against the page count of the whole document, so `z` is the last page whichever `Page` call produced it.
- `SourcePages` names the file's pages to use (every page of the file when unset). The target pages take them in order: the first target page the first source page, the second the second, and so on.
- `RepeatSourcePages` names the file pages to cycle through once `SourcePages` runs out. Without it the layer stops there, and the remaining target pages get none. `SourcePages("1")` with `RepeatSourcePages("1")` puts the file's first page on every target page.

Layers apply in the order they were added, and an underlay is drawn before the page's own background and content. A layer page is drawn into the new document (its text, paths, clipping, color and transparency become ordinary content of the new page, with fonts re-embedded and the text keeping its text map), not copied object for object; it is clipped to its own page box and placed at the top-left of the page it lands on. Images (JPEG, JPEG 2000, CCITT fax, JBIG2 and the Flate/LZW/run-length family, with stencil, color-key and soft masks) axial, radial and mesh gradients, and luminosity and alpha soft masks come across too. What the importer cannot draw yet - and fonts that are not embedded as a TrueType, OpenType, CFF or Type 1 program - is left out of the layer, so check a layer file renders as you expect. A file protected with AES (128 or 256 bit) and the empty user password (the usual "no editing or copying" protection) is opened; one that needs a password to open, or that uses RC4, throws `NotSupportedException`. A file that is not a PDF throws `InvalidDataException`, and a malformed range throws `FormatException`, both before any page is drawn.

A layer also brings the navigation of the pages it draws. Their links (a web address, or a link to another page of the file) are added to the page they land on, a link to a page of the file leading to the page that page was drawn on; a link to a page that was not drawn is left out. The file's named destinations that lead to a drawn page, and its outline entries for drawn pages (with the entries they nest under, kept as plain headings), join the document's own; the outline comes after the document's own entries. The file's title, author, subject, keywords and language fill whichever of those the document does not set itself, and its attached files are attached to the document (not for PDF/A-1 and PDF/A-2, which do not allow attachments). A file's PDF/A or PDF/X claim is never taken over, since the document's content is not the file's: the document conforms to the level its own `PdfAConformance` and `PdfXConformance` ask for. The one marker that is used is the file's output intent, for a document that was not given an output intent profile of its own and is not building to PDF/A (which brings its own): a document building to PDF/X needs one, and any other document then records what its colors are meant for, without claiming a level. A layer page's interactive form fields (text fields, multi-line text fields, check boxes, radio buttons, drop-downs, list boxes, push buttons and signature fields) are added to the page as real fields, drawn with the appearance the file gave them; a page drawn more than once gets its fields again under a numbered name (`name_2`). Its other annotations (highlights, underlines, notes, stamps, drawings, shapes) are added as real annotations with their contents, colors, opacity, border width, marked regions, ink strokes and appearance, so they can still be selected and edited in a reader; one with no appearance stream, one marked hidden, and pop-up windows are left out. Actions are not carried: a push button does nothing, and a signature field comes across unsigned (the signature would no longer match the new document). When the document is tagged (`EnableTaggedPdf`), the logical structure of a layer's pages comes across too: the headings, paragraphs, lists, tables and figures the file tagged (with a figure's alternative text) join the document's structure tree, using the standard type a custom tag's role map names, and everything the file did not tag is marked as an artifact so the layer adds no untagged content. Each element keeps its language, actual text, title and attributes (a table header's scope, a cell's spans), a link's structure element is tied to its annotation, and the elements are in the order of the file's structure tree rather than the order they are drawn in. Elements with no marked content or link on the page, class maps and element identifiers are not carried. In an untagged document nothing is marked.

The same importer is available on its own as `PdfPageSource` in [PeachDrawing.PDF](peachdrawing-pdf.md#drawing-a-page-of-an-existing-pdf).

## Text and rich text

```csharp
container.Text("Plain paragraph text.");

container.Text(t =>
{
    t.Alignment(TextAlignment.Justify);
    t.Span("Regular, ");
    t.Span("bold").Bold();
    t.Span(", and ");
    t.Span("italic red").Italic().FontColor(PdfColor.Red);
    t.Span(" text, plus ");
    t.Span("underlined").Underline().DecorationColor(PdfColor.Blue).DecorationStyle(PdfTextDecorationStyle.Wavy);
    t.Span(" and a ");
    t.Span("superscript").Superscript();
    t.Span(" footnote marker.");
});
```

`ITextStyle` (shared by `DefaultTextStyle` and every span) also covers `FontWeight(int)` (a raw 1–1000 weight, not just `Bold()`) and the named weights `Thin()`, `ExtraLight()`, `Light()`, `NormalWeight()`, `Medium()`, `SemiBold()`, `ExtraBold()` and `Black()`, `WrapAnywhere()` (`overflow-wrap: anywhere`: only a word too long for its line breaks, unlike `BreakAnywhere()`), the span's `DecorationSolid()`/`DecorationDouble()`/`DecorationDotted()`/`DecorationDashed()`/`DecorationWavy()` beside `DecorationStyle(...)`, and the paragraph's `AlignLeft()`/`AlignCenter()`/`AlignRight()`/`Justify()`/`AlignStart()`/`AlignEnd()` beside `Alignment(...)`, `LetterSpacing`/`WordSpacing`, `LineHeight`, `Subscript()`, `FontFeature(tag, enabled)` for OpenType features, `Direction(PdfTextDirection.Rtl)` for right-to-left paragraphs (or `PdfTextDirection.Auto` to detect it from the span's own text — the same first-strong-character detection `dir="auto"` uses on the HTML side), and `BreakAnywhere()`. A container itself has `ParagraphFirstLineIndentation`, `ParagraphSpacing`, and `ClampLines(n, ellipsis)` to truncate a block after a fixed number of lines, marking the cut with the usual "…" by default, a custom string (e.g. `ClampLines(2, "… [continued]")`), or nothing at all (`ClampLines(2, "")`). `ITextSpanContainer.Element(content => ...)` inserts arbitrary container content — an image, a styled box — inline between spans.

## Images

```csharp
container.Image(imageBytes);                 // byte[] - raster or SVG, detected automatically
container.Image(stream);                     // Stream, read fully
container.Image(new Uri("https://example.com/logo.png"));
container.Image(@"C:\assets\logo.png");      // local file path

// Reuse the same resolved image in more than one place - decoded once, not once per placement:
var logo = PdfImage.FromFile(@"C:\assets\logo.png");
container.Image(logo);
otherContainer.Image(logo);
```

`Image(byte[])`/`Image(Stream)` decode directly into the image the container places (no `data:` URI round trip); `Image(Uri)`/`Image(string filePath)` still load lazily, over the network or from disk. `PdfImage.FromFile`/`FromBytes`/`FromStream` load once and cache the decoded result, so placing the same `PdfImage` instance in more than one container (even across pages) decodes its source only the first time.

An image placed with `Image` sizes itself from its own intrinsic dimensions (the raster's pixel size, or an SVG's `width`/`height`/`viewBox`) unless the image itself - not the container it's chained onto - is given an explicit size; `Width`/`Height` called before `Image`/`Svg` sizes the *container* the image sits in, which the image doesn't automatically stretch to fill (ordinary CSS replaced-element sizing - the same as an `<img>` with no `width`/`height` of its own inside a sized `<div>`). To make image content fill a container of a known size, generate or author it at that size directly, or use the dynamic overloads below, which do fill by default.

### Standalone SVG

```csharp
container.Svg(svgMarkup);   // string
container.Svg(stream);      // Stream, read fully
container.Svg(svgBytes);    // byte[]
```

Parses SVG markup directly into a real vector image, painted with PeachPDF's own SVG renderer - the same one an inline `<svg>` or `<img src="x.svg">` already uses on the HTML side, so anything on the [SVG feature matrix](supported-svg-features.md) works here too.

### Dynamic (size-aware) content

```csharp
container.Width(300).Height(160).Image(size =>
{
    // size.Width/size.Height are the container's own resolved point size - generate content
    // at exactly that size instead of a guessed fixed one.
    return RenderChartAsPng((int)size.Width, (int)size.Height);
});

container.Width(300).Height(160).Svg(size => RenderChartAsSvgMarkup(size.Width, size.Height));
```

`Image(Func<PdfSize, byte[]>)`/`Svg(Func<PdfSize, string>)` run their callback once layout knows the container's resolved size, and - unlike the other overloads above - fill that container by default (`width: 100%; height: 100%`), so the generated content is sized to fit rather than needing its own explicit dimensions. The container itself still needs a definite resolved size for this to mean anything: an explicit `Width`/`Height`, or an ancestor that already has one (the page content area, a table cell with a definite column width, a `Row`/`Column` item with an explicit size); an indefinite container throws `InvalidOperationException` rather than generating content at a garbled or zero size. Each callback runs exactly once, even across the layout engine's own internal convergence passes.

## Barcodes

`QrCode`, `DataMatrix`, `Code128`, `Gs1128`, `Ean13`, `Ean8` and `UpcA` place a barcode in a container. Each is a terminal method (once per container) and takes an optional `Action<BarcodeStyle>`:

```csharp
container.Column(column =>
{
    column.Item().QrCode("https://peachpdf.net/", s => s.ModuleSize = PdfLength.Points(2.5));
    column.Item().Code128("PeachPDF-2026", s => s.ModuleSize = PdfLength.Points(1.1));
    column.Item().Gs1128("(01)09501101530003(10)AB-123");
    column.Item().Ean13("590123412345");     // 12 digits, or 13 with the check digit
    column.Item().DataMatrix("PeachPDF", s =>
    {
        s.ModuleSize = PdfLength.Millimeters(1);
        s.Color = PdfColor.FromRgb(0, 60, 120);
        s.BackgroundColor = PdfColor.White;
        s.AltText = "Order PeachPDF";
    });
});
```

Barcodes are drawn as **vector rectangles** (one path, placed as SVG artwork rather than a bitmap), so they stay sharp at any zoom or print resolution. The symbol's size follows from `BarcodeStyle.ModuleSize` (an absolute length: the narrowest bar or one square module; default 2pt for QR code and Data Matrix, 1pt for linear codes) and includes the standard's light margin. `BarcodeStyle.Options` is the [`BarcodeOptions`](peachdrawing-core.md#barcodes-on-any-canvas) of the symbology - QR error correction and version, Data Matrix size, bar height, `ShowText` for the digits under a linear code, `QuietZone`. A transparent background is the default; give `BackgroundColor` when the page behind a barcode is not light. `AltText` (defaulting to the barcode's text) becomes the image's alternative text in a tagged PDF.

`Barcode(barcode, configure)` places a `PeachDrawing.Core.Barcodes.Barcode` you created yourself (keeping the options it was created with), for example to read its `Columns`/`Rows` first.

## HTML fragments and slots

`Html(markup)` parses an HTML fragment (through the same parser and cascade the HTML-string rendering path
uses) and splices it into a container's tree in place:

```csharp
container.Html("""
    <table>
      <tr><td>Row 1</td><td>Data</td></tr>
      <tr><td>Row 2</td><td>Data</td></tr>
    </table>
    """);
```

Unlike every other terminal method here, a fragment can contain more than one top-level element - real HTML
semantics apply throughout (UA default styles, an anonymous-table fixup for a bare `<tr>`, the fragment's own
`<style>` tag). Pass a stylesheet for the fragment's own class/id-driven styling to cascade against:

```csharp
var cardStyles = await generator.ParseStyleSheet(".highlight { background: yellow; }");
container.Html("""<p class="highlight">Important</p>""", cardStyles);
```

A `<link rel="stylesheet">` inside the fragment is never loaded (there is no document context to resolve it
through at this point in building the tree) - author a `<style>` tag, or pass CSS via the stylesheet parameter,
instead. `Stream`/`byte[]` overloads exist alongside the `string` one, matching `Svg`'s own shape.

### Slots

A fragment can declare replaceable `<slot>` points, Web-Components style:

```csharp
container.Html(
    """<div class="card"><slot name="body">Loading…</slot></div>""",
    onSlot: (slot, slotContainer) =>
    {
        if (slot.Name == "body")
        {
            slotContainer.Text("Real content, filled in from C#.");
        }
    });
```

A `<slot>` inside a `<template shadowrootmode>` of the fragment is not a hole of this kind but a real slot of that [shadow tree](html-css-support.md#shadow-dom), taking the children of its host. `onSlot` fires once per other `<slot>` element in the fragment (in document order, regardless of name), with a
`SlotContext` (its `Name` and `Attributes`) and an `IContainer` positioned to replace it - populate it the same
way any other container is populated. A slot the callback leaves untouched (including when `onSlot` is `null`
altogether) keeps its own fallback content - whatever markup it contained - exactly as authored.

## Hyperlinks and bookmarks

```csharp
container.Hyperlink("https://peachpdf.net/").Text("Visit our site");

container.Bookmark("Chapter One", level: 1).Text("Chapter One");
```

`Hyperlink` produces a real PDF link annotation; `Bookmark` adds a real PDF outline (sidebar) entry, at the given nesting level (1 = top level) — both reuse the same generic link/bookmark machinery an HTML `<a href>`/heading already gets.

## Rows and columns

Backed by PeachPDF's flexbox layout engine:

```csharp
container.Row(row =>
{
    row.Spacing(8);
    row.Item().Width(80).Height(40).Background(PdfColor.Red);
    row.Item().Grow().Height(40).Background(PdfColor.Green); // fills remaining space
    row.Item().Width(80).Height(40).Background(PdfColor.Blue);
});

container.Column(column =>
{
    column.Spacing(6);
    column.Item().Text("First line");
    column.Item().Text("Second line");
});
```

`Grow(ratio)` maps to `flex-grow`; combine it with an explicit `Width`/`Height` on sibling items for a "fixed items plus one flexible item" layout. A growing item starts from its content size and takes its share of the free space on top of it, as `flex-grow` with an `auto` `flex-basis` does in CSS, so two `Grow()` items holding different content are not the same width; give each the same `Width` (a percentage, say) for equal columns.

`AlignLeft()`/`AlignCenter()`/`AlignRight()` position a container within its parent (with auto margins, so give it a `Width` narrower than the parent - or leave it auto-width, and it shrinks to its content). They work on both `Row` and `Column` items. Text inside a container is aligned separately, with `Alignment(...)` on the text (`t.Alignment(TextAlignment.Right)`).

## Tables

Backed by the real CSS table layout algorithm, including colspan/rowspan:

```csharp
container.Table(table =>
{
    table.Columns(columns =>
    {
        columns.FixedColumn(80);   // an absolute width
        columns.RelativeColumn(2); // shares the remaining width, weighted against other relative columns
        columns.RelativeColumn(1);
    });
    table.Header(header =>
    {
        header.Cell().Text("ID");
        header.Cell().Text("Name");
        header.Cell().Text("Amount");
    });
    table.Row(row =>
    {
        row.Cell().Text("1");
        row.Cell(columnSpan: 2).Text("A row spanning two columns");
    });
});
```

To right-align a column of amounts, align the cells' text — `row.Cell().AlignRight().Text("3.20")` (or `Text(t => { t.Alignment(TextAlignment.Right); t.Span("3.20"); })`). Margins do not apply to a table cell, so on a cell `AlignLeft()`/`AlignCenter()`/`AlignRight()` align the cell's content instead of positioning it.

`Header`/`Footer` repeat on every physical page the table spans, exactly like a real `<thead>`/`<tfoot>`.

## Lists

Backed by PeachPDF's own `list-style-type`/`list-style-position`/`list-style-image` support, which already covers dozens of numbering systems:

```csharp
container.OrderedList(list =>
{
    list.Item().Text("First");
    list.Item().Text("Second");
}, PdfListMarkerType.UpperRoman); // → I., II., ...

container.UnorderedList(list =>
{
    list.Position(PdfListMarkerPosition.Inside);
    list.Item().Text("Bulleted");
}, PdfListMarkerType.Square);
```

`IListDescriptor.MarkerImage(...)` uses an image as every item's marker instead of a bullet/number; `MarkerText("→ ")` uses a literal custom marker string.

## Headers, footers, and page numbers

```csharp
page.Header(header =>
{
    header.Text("My Document");
});
page.Footer(footer =>
{
    footer.Text(t =>
    {
        t.Alignment(TextAlignment.Center);
        t.Span("Page ");
        t.CurrentPageNumber();
        t.Span(" of ");
        t.TotalPages();
    });
});
```

`Header`/`Footer` content repeats at the top/bottom of every physical page the page's own content paginates across (the same `position: running()` + `@page` margin-box mechanism an HTML document uses for repeating headers). `CurrentPageNumber()`/`TotalPages()` only resolve inside `Header`/`Footer` content — a page number has no meaning in ordinary flowing content.

### Sectioned page numbers

A page count scoped to a named part of the document, rather than the whole thing - "Page 2 of 5" within a chapter, not the whole report:

```csharp
container.Column(column =>
{
    column.Item().Text("Cover / table of contents...");

    column.Item().BeginPageNumberOfSection("chapter1").Text("Chapter 1");
    column.Item().Text("Chapter 1 content, spanning several pages...");
    column.Item().EndPageNumberOfSection("chapter1").Text("End of Chapter 1.");

    column.Item().Text("Appendix...");
});

page.Footer(footer => footer.Text(t =>
{
    t.Span("Page ");
    t.PageNumberWithinSection("chapter1");
    t.Span(" of ");
    t.TotalPagesWithinSection("chapter1");
}));
```

`BeginPageNumberOfSection(id)`/`EndPageNumberOfSection(id)` are decorators, like `Bookmark` - they tag whatever container they're chained onto (rather than placing content of their own), so chain one before that container's own terminal content and it can go anywhere in a page's normal content flow (not just `Header`/`Footer`). `PageNumberWithinSection(id)`/`TotalPagesWithinSection(id)` then resolve against the physical pages that pair of tagged containers land on, the same way `CurrentPageNumber()`/`TotalPages()` do - only inside `Header`/`Footer` content, and continuously renumbered per document page. The current-page-within-section number is deliberately unclamped outside the section itself: it climbs by exactly one per document page throughout the whole document, so it reads non-positive before the section starts and past the total after it ends - a footer that only wants to show it inside the section's own pages should condition on that itself. An id with no matching `BeginPageNumberOfSection` call (a typo, or a forgotten call) resolves to `1` rather than throwing, the same fallback an unresolved `target-counter()` reference already uses.

### PDF page labels

A PDF viewer shows each page's *label* in its page box and thumbnails ("iv", "A-3") instead of its position. Labels are stored in the file, separately from
the numbers a footer prints. `PageLabel(style, prefix, startNumber)` on a page descriptor starts a label range at that section's first page:

```csharp
doc.Page(page =>
{
    page.PageLabel(PdfPageLabelStyle.RomanLower);                      // i, ii, iii ...
    page.Content(c => c.Text("Front matter"));
});
doc.Page(page =>
{
    page.PageLabel(PdfPageLabelStyle.Decimal);                         // 1, 2, 3 ...
    page.Content(c => c.Text("Body"));
});
doc.Page(page =>
{
    page.PageLabel(PdfPageLabelStyle.Decimal, prefix: "A-");           // A-1, A-2 ...
    page.Content(c => c.Text("Appendix"));
});
```

A label runs on over every later page until another section sets one, so a section that should go back to plain numbering sets `Decimal` itself. A
section that paginates over several pages labels each in turn. Pages of an added PDF (`Append`, `Prepend`) carry the labels the PDF had. To label by
position instead, `doc.PageLabels([new PdfPageLabelRange(startPageIndex, style, prefix, startNumber)])` takes ranges counted from the document's first page,
added PDFs included, and replaces a section's own range at the same page; a start past the last page throws when the document is built. A document
that asks for no labels writes none.

## Merging documents

`DocumentMerge` writes several declarative documents into one PDF. Each part is the callback that builds one document, exactly what `CreateDocument` takes:

```csharp
static Action<IDocumentBuilder> Report(string title) => doc => doc.Page(page =>
{
    page.Size(420, 595).Margin(30);
    page.Header(h => h.Text(title));
    page.Content(c => c.Text("..."));
    page.Footer(f => f.Text(t => { t.CurrentPageNumber(); t.Span(" of "); t.TotalPages(); }));
});

var merge = DocumentMerge.Of(Report("Q1"), Report("Q2")).UseContinuousPageNumbers();
var document = await generator.CreateMergedDocument(merge);
```

`AddMergedPages(document, merge)` appends a merge to a document that already has pages, the way `AddPages` does for one document.

- `UseOriginalPageNumbers()` (the default) lets each part number its own pages: two parts of 2 and 3 pages read 1, 2, 1, 2, 3, each footer with its own total.
- `UseContinuousPageNumbers()` makes the parts one run: the same parts read 1, 2, 3, 4, 5, and `TotalPages()` is 5 in every footer.

Numbering the parts as one run needs every page count before any page is drawn, so the parts are laid out once to count and again to draw, and each callback runs twice: build the document from the callback's own state, not from anything that must happen once. Only the page numbers a document prints change (`counter(page)`, `counter(pages)` and `target-counter(..., page)`); `@page` rules (`:first`, `:left`, `:right`) still select by a page's place in its own part, so each part's cover page is its own `:first` page. A part with several `Page` calls numbers them as one run in both modes, where a document built by `CreateDocument` alone restarts the numbering at each `Page` call. File layers added inside a part (`OverlayFile`, `UnderlayFile`) read their target pages against the merged document, so `"1"` is the first page of the first part.

The `PdfGenerateConfig` passed to `CreateMergedDocument` applies to every part. To put PDF files that already exist in the document, see [Adding existing PDFs](#adding-existing-pdfs) below; to work on the saved files themselves, use `PdfOperation` from [PeachDrawing.PDF](peachdrawing-pdf.md#merging-and-working-on-existing-pdfs).

## Adding existing PDFs

`Append` and `Prepend` on the document builder write the pages of an existing PDF into the document being generated, as a section like a `Page` call is. The sections come out in the order of the calls:

```csharp
var document = await generator.CreateDocument(doc =>
{
    doc.Append(File.ReadAllBytes("cover.pdf"));       // first: nothing comes before it

    doc.Page(page =>
    {
        page.Size(PageSize.A4);
        page.Margin(20);
        page.Content(c => c.Text("The permit"));
    });

    doc.Append(File.ReadAllBytes("regulations.pdf")); // last
});
```

`Prepend` puts the PDF before everything else wherever it is called (several `Prepend` calls keep their order). `Append` and `Prepend` take the bytes of a file, a `Stream`, or a `PdfOperation`, which chooses pages (`TakePages("2-5")`), joins several files (`MergeFile`) or stamps a layer on them (`OverlayFile`) before they are added. A file that needs a password takes it as the `password` argument.

- The pages become part of the document, so its `PdfGenerateConfig` covers the whole file: PDF/A or PDF/X conformance, encryption, linearization and the metadata are the document's own. The added pages are not tagged, so a document that claims an accessible level (PDF/UA, PDF/A-1a, 2a or 3a) does not get tags for them. An operation that encrypts, linearizes, attaches files or extends the metadata is refused, since those belong to the whole file; set them in the config. The title, author and the other document information of an added file are not taken, nor are its attachments.
- The links, outline, named destinations, form fields and annotations of an added file are carried across and lead to the pages they now are on. A form field whose name an earlier added file already uses is renamed (`total`, `total_2`). Named destinations of an added file keep their names, so one that shares a name with an anchor of the generated pages (an `id` a link jumps to) is ambiguous: avoid reusing the same names.
- The `mode` argument chooses how the pages are taken. `PdfCopyMode.Redraw` (the default) draws each page again into the document, so it follows the document's conformance level and color settings; `PdfCopyMode.ObjectCopy` copies the page objects as they are, which keeps the file's own content byte for byte (its fonts, images and text stay exactly as they were) but does not bring it into line with the document's PDF/A or PDF/X profile.
- `UseContinuousPageNumbers()` on the builder numbers the generated pages as one run with the added ones (every generated section is laid out twice, once to count and once to draw): with a two-page PDF before a one-page document the footer reads "3 of 3". Without it the generated pages number from 1 and count only themselves. The numbers a document prints change, and `@page` rules (`:first` and the like) still select by a page's place among the generated pages.
- File layers (`OverlayFile`, `UnderlayFile`) read their target pages against the whole document and are drawn on the generated pages only; the pages added from other PDFs are left as they are.

A `DocumentMerge` part can use `Append` and `Prepend` too. With `UseContinuousPageNumbers()` on the merge the added pages are counted in the run; with original numbering they count only if the part's builder called `UseContinuousPageNumbers()` itself.

## Known limitations

- **No `Placeholder` prototyping element** — unlike every other terminal method here, a placeholder has no CSS mapping at all, so it needs genuinely new paint code rather than a wrapper over an existing property.
- **No per-image compression/DPI override, or `ShrinkToFit`/`ScaleToPageSize`** for a declarative document — each of these needs a re-run of the whole builder callback that a hand-built tree has no equivalent for; document-wide settings on `PdfGenerateConfig` (`DownscaleImages`, `PixelsPerInch`, ...) still apply.
- **A bare type or universal selector in a document-level stylesheet matches this API's own internal box structure** — every anonymous container defaults to a synthetic `"div"` tag (`img`/`a` for images/hyperlinks, and the HTML names for a table's parts) unless renamed with `Tag(...)`, so a rule like `div { ... }` or `* { ... }` matches broadly; prefer class/id selectors, or `Tag(...)`, for predictable targeting.
- **No vertical writing modes for the declarative API** — a document-level stylesheet's `writing-mode` resolves onto individual boxes' computed style but the document root stays fixed at `horizontal-tb` regardless (a separate, much larger feature than this one, and orthogonal to it).
- **A `<link rel="stylesheet">` inside an `Html(...)` fragment is never loaded** — there is no document context yet at the point a fragment is spliced in to resolve a network/relative URL through; author a `<style>` tag, or pass CSS via `Html`'s own stylesheet parameter, instead.
- **A `float: footnote` element inside an `Html(...)` fragment renders as ordinary inline content** rather than being detached into a footnote area — footnote detachment needs a real document context the fragment doesn't have at splice time.
