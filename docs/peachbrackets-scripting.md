# PeachBrackets.Scripting

`PeachBrackets.Scripting` runs the JavaScript of an HTML document with the [Jint](https://github.com/sebastienros/jint) interpreter, so a page that
builds itself with a script (a list filled from data, a chart drawn with the DOM, a layout fixed up by a few lines of code) renders as it would in a
browser. It is a pure .NET package: no browser, no external process, and it is trimmable and Native AOT compatible.

Scripting is **off by default**, and [PeachBrackets](peachbrackets.md) and [PeachPDF](getting-started.md) do not depend on this package. Without a
script host, `<script>` elements are ignored and `<noscript>` content is rendered. Add the package and set a host to turn scripting on.

```bash
dotnet add package PeachBrackets.Scripting
```

```csharp
using PeachBrackets.Scripting;

// PeachPDF
var config = new PdfGenerateConfig { ScriptHost = new JintScriptHost() };
var pdf = await new PdfGenerator().GeneratePdf(html, config);

// PeachBrackets, with no PDF involved
var options = new HtmlDocumentOptions { ScriptHost = new JintScriptHost() };
using var document = await HtmlDocument.LoadAsync(html, renderContext, options);
```

The command-line tool has the same switch: `peachpdf --enable-scripting page.html -o page.pdf`.

## How it runs

Scripts run **while the document loads**: after the HTML is parsed and before any style sheet is applied. They run in document order (`defer` and
`async` external scripts after the rest), then `DOMContentLoaded` and `load` are fired. What the scripts leave in the document is what is styled,
laid out and painted; a page whose scripts change nothing is loaded from its own source. A page they changed is styled from the DOM they left:
the scripts work on the [DOM](peachbrackets-dom.md) the HTML parser builds (a host is handed the `Document` and a `ScriptHostServices` for it: the layout reads, fonts, images, canvases, media, colors and the network), and the layout tree is made
from that DOM, not from the DOM written out as markup and parsed again, so a script-built tree keeps what HTML markup could not say, such as a shadow root.
Parsing builds the DOM without telling the script about it: the first change a script hears of is its own.

A document has no wall clock, so timers and animation frames run on a **virtual clock**: `setTimeout`, `setInterval` and `requestAnimationFrame`
callbacks are played in order of their time, as fast as they run, until none is left. A page that fills itself in from a `setTimeout`, or a
reftest-style page that removes a class when it is ready, is complete when it is laid out. The limits below keep a timer that sets itself again from
running forever.

Each document gets its own JavaScript engine, so one `JintScriptHost` may be shared by any number of documents, including ones loading at the same time.

## After layout

A document is laid out after its scripts have run, and a script can ask to be called then. `Prince.registerPostLayoutFunc(fn)` registers a function that runs once after the next layout; if it changes the document, the document is laid out again and the functions registered meanwhile run after that, until a pass changes nothing and registers nothing, or the pass limit is reached (`HtmlDocumentOptions.MaxLayoutPasses`, `PdfGenerateConfig.MaxLayoutPasses` and `peachpdf --max-passes`; default 16, 0 for no limit, and a change made on the last allowed pass is not laid out). A function that registers itself and changes the document on every pass therefore runs until the limit. `Prince.pageCount` is the number of pages of the last layout (0 before the first). When the layout is final, `complete` fires on `Prince` (`Prince.addEventListener('complete', fn)` or `Prince.oncomplete = fn`) once; a change made in it is not laid out. A document keeps its scripts' DOM and engine alive only when a script registered one of these; otherwise they are released when the scripts finish. `document.readyState` changes fire `readystatechange`.

A host built on PeachBrackets gets the same through `IScriptHost.LayoutCompletedAsync` (called after each layout; return true to be called again) and `LayoutFinishedAsync`, with `ScriptHostServices.KeepAlive` set from `RunAsync` to ask for them.

## Text a script computes: `prince-script()`

A style sheet can ask a script for text. `Prince.addScriptFunc(name, fn)` registers a function, and the content item `prince-script(name, item, item...)` calls it while the document is laid out: each `item` is a content item (a string, `counter()`, `counters()`, `attr()`, `string()`...) resolved to text, those texts are the function's arguments, and what it returns is inserted as text. It works wherever a content list does: `content` of a box or pseudo-element, the margin boxes of `@page` rules (where `counter(page)` and `counter(pages)` are the page being made and the page count), and `bookmark-label`.

```css
li::marker { content: prince-script(words, counter(list-item)) "." }
@page { @top-center { content: prince-script(stamp, counter(page), counter(pages)) } }
```

```js
Prince.addScriptFunc('words', n => ['one', 'two', 'three'][n - 1] || n);
Prince.addScriptFunc('stamp', (page, pages) => 'page ' + page + ' of ' + pages);
```

The function runs synchronously and is called each time the text is made, so it is called again when the document is laid out again. A name with no function, or no script host, gives empty text; a function that throws is logged and gives empty text. A document that registered a function stays live, as for post-layout functions, so the function is there when layout asks. A `string-set` value and a PDF page label are not made from it yet.

## Reading the laid-out boxes

After layout a script can ask where things ended up. Set `Prince.trackBoxes = true`, then in a post-layout function or the `complete` handler call `element.getPrinceBoxes()`: one box for each piece of the element, which is one on each page it reaches (and one for each line an inline element wraps over). A box has `type` (`BODY` for a page's content area, `BOX`, `SPAN`, `TEXT`, `IMAGE`, `SVG`, `FOOTNOTES`), `pageNum` (from 1), `x`, `y`, `w` and `h` in points with the origin at the lower left of the page, the used `marginTop`/`marginRight`/`marginBottom`/`marginLeft`, `padding…` and `border…` widths, `pseudo` (`before`, `after`, `marker`... for generated content, else null), `text` and `src` (for a text run and an image), and `element`, `parent` and `children`, which are read when asked for. A host written in C# reads the same tree from `ScriptLayout.Pages` and `ScriptLayout.GetBoxes(element)` (a `BoxReport` has its position from the top left, as everything else in PeachBrackets does).

`LINE`, `COLUMN`, `FLEXLINE` and `FLOATS` boxes are not reported, and a box has no `baseline`: text sits in the box that owns it, one `TEXT` box for each line of it, and a float or a column is an ordinary box of its element. The text of a box comes before its child boxes whatever their order in the source.

## Layout reads while scripts run

A script that asks where something is (`getBoundingClientRect`, `offsetWidth`, `getComputedStyle` for a used value, `elementFromPoint`, the caret and selection geometry) is answered from **the page's own document**: there is one DOM, which the scripts change, and one tree of boxes made from it, which is the document's own. No second document is ever made of the page to answer a read. The boxes are made from the DOM at the first read that needs them and are then **brought up to date in place** as the scripts change the DOM, or made again from it where a change cannot be followed (the document then holds one tree at a time, never two); the answer is the one a fresh load of the same markup gives, and the difference is only the time it takes (an update costs a part of a load, as the work is the changed block and one layout pass, not the whole page). When the scripts of the first run are done, those boxes are the document's: the load that follows them is skipped when they are current. Later, while the document is shown, the scripts of an input event or of a hook after a layout work the same way: their reads and changes are in the document's own boxes, and the document is laid out once, afterwards. A document a script makes (`document.implementation.createHTMLDocument`, an iframe's) has a document of its own, which is its only layout.

A picture of an element drawn for a script (`drawElementImage`) is painted from the same boxes, with an image of another origin left out of it and a video in it shown at the position of the live element.

What a script can change that is followed in place:

- the `style` attribute, `class`, and attributes the boxes do not read when they are made (`id`, `data-*`, `aria-*`, `title`, `role`, `hidden`, `href`, the presentational ones...), by cascading again the element and what is under it (under its parent when a rule uses `+` or `~`);
- the children and the text of an element (`textContent`, `innerHTML`, `appendChild`, `replaceChildren`...), by making the boxes of the block that holds it again: lists, tables, images, form controls, inline SVG, players (`video`, `audio`, `iframe`, `canvas`, `object`), MathML, shadow trees and their hosts, counters and quotes, `display: contents`, page floats, `dir` and `lang`;
- an attribute the boxes do read when they are made (`src`, `value`, `size`, an image's `width`, a `display` toggle...), by making the block around the element again;
- a `style` or `link` element added, taken out or changed, by collecting the style sheets again (not in a document with shadow trees, and not when the rules on pseudo-elements differ);
- container queries, which the layout answers by loading again from the tree as part of laying out.

A `:has()` rule does not stop any of that unless the change can alter what it matches: the update compares what each such rule matched before and after, and loads again only when it differs. A `::selection` or `:read-only` rule changes nothing about layout and is ignored; `:empty`, `::first-letter`, `::first-line`, `:placeholder-shown` and `:blank` read the text of an element, so a text or child-list change under them makes the boxes again from the tree.

What still makes the boxes again from the tree: footnotes, `string-set`, running elements and `target-counter()`/`target-text()` (they are numbered or collected through the whole document), a style-sheet change in a document with shadow trees, a block that is itself a shadow host, an element with a shadow tree in the changed content that is assigned to a slot, an inline split by a block, more than 5000 elements in the changed content, and more than 256 changes between two reads.

A read of style alone (`getComputedStyle`) is answered as soon as the boxes are up to date, without laying the document out; the layout waits for the first read that needs geometry and then covers every change since, so a script that writes and reads styles in a loop pays for one layout, not one for each read.

To see which applies to a page, read the log: when the scripts finish, an information entry (`ScriptPendingWork`) says how many times the boxes were made again from the tree for a layout read, how many times they were brought up to date, how long each took, and, after "what could not be followed", the reason for each with its count. A callback that took long says how much of its time went to answering layout reads.

While the document is being laid out (a function a `prince-script()` runs, called from the layout), a script has no layout to read yet and a read answers with nothing; the hook that runs after the final layout (`complete`) reads the layout as it stands, and what it changes reaches the document with the next input or hook, not the pages. In C# the same figures are `ScriptHostServices.ProbeBuilds`, `ProbeUpdates`, `ProbeTime`, `ProbeUpdateTime` and `ProbeRefusals`.

## The PDF object

With PeachPDF and a script host, a script can set properties of the PDF it is turned into. `PDF` and `Prince.failStatus` are added by PeachPDF itself through the mechanism below, so they exist only when PeachPDF runs the document:

| Member | Effect |
|---|---|
| `PDF.title`, `subject`, `author`, `keywords`, `creator`, `lang` | The document information and language. They replace what the HTML says (`<title>`, `<meta>`, `<html lang>`) and give way to a value set in `PdfGenerateConfig.Metadata`. |
| `PDF.pageMode` | `auto`, `show-bookmarks`, `show-thumbnails`, `fullscreen` or `show-attachments`: what a viewer shows beside the pages. |
| `PDF.pageLayout` | `auto`, `single-page`, `one-column`, `two-column` (or `two-column-left`), `two-column-right`, `two-page` (or `two-page-left`), `two-page-right`. |
| `PDF.openAction` | `print`, `fit-page` or `fit-width` (also written `zoom(fit-page)`, `zoom(fit-width)`). `print` is refused for a PDF/A or PDF/X file when the file is configured. |
| `PDF.printScaling`, `duplex`, `displayDocTitle` | The viewer preferences: `auto` or `none`; `auto`, `simplex`, `duplex-flip-short-edge`, `duplex-flip-long-edge`; and a boolean. |
| `PDF.encrypt`, `userPassword`, `ownerPassword`, `allowPrint`, `allowModify`, `allowCopy`, `allowAnnotate` | Encrypts the file (AES-256) with those passwords and permissions. A script can ask for encryption only when `PdfGenerateConfig.Encryption` is null; it never changes or removes a configured one. `PDF.keyBits` reads `256`, and assigning any other value is an error. |
| `PDF.compress`, `PDF.xmpMetadata` | Whether content streams are compressed; whether the XMP packet is written. |
| `PDF.attachFile(url, description)` | Attaches a file, read when the layout is final through the document's loader (a relative address is resolved against the document's). |
| `PDF.pages` | The boxes of the final layout, one tree per page, as `getPrinceBoxes` describes them (`type`, `pageNum`, `x`, `y`, `w`, `h`, `text`, `src`, `pseudo`, `element` and `children`); null before the document is laid out, so read it in a `complete` handler. |
| `Prince.failStatus` | Set it to true (for example in a `complete` handler that finds content overflowing) and the conversion ends with `PdfFailSafeException` and no PDF; the CLI reports it as an error and exits 1. |

A property that takes one of a few names throws for any other, so the script finds out as it runs. The settings a script leaves unset fall back to `PdfGenerateConfig` and the document. `PDF.profile`, `outputIntent`, `embedFonts`, `subsetFonts`, `artificialFonts`, `objectStreams`, `colorConversion` and the other members other print engines have are not provided: the conformance level and color setup are decided before the scripts run, and fonts are always embedded and subset.

## Adding your own objects

A host adds JavaScript objects to the scripts without referencing Jint or this package. A `ScriptApi` (in `PeachBrackets`, namespace `PeachBrackets.ScriptHosting`) is a named global with properties, methods and events, built from plain C# delegates and `ScriptValue`s (undefined, null, boolean, number, text, arrays, objects, functions and nodes convert both ways). Put it in `HtmlDocumentOptions.ScriptApis` (PeachPDF: `PdfGenerateConfig.ScriptApis`) and the script host installs it before the scripts run:

```csharp
var settings = new ScriptApi("Settings")
    .AddProperty("title", () => title, value => title = value.AsString() ?? "")
    .AddMethod("greet", args => "hello " + args[0].AsString())
    .AddEvent("ready");

settings.LayoutFinished += layout => Console.WriteLine(layout.PageCount);
options.ScriptApis.Add(settings);
```

A script reads and assigns the properties, calls the methods, and listens to events with `Settings.addEventListener('ready', fn)` or `Settings.onready = fn`; `settings.Raise("ready", detail)` sends one. A method that throws reaches the script as an `Error` it can catch. The object is told when the scripts are about to run (`ScriptsStarting`, with the `ScriptHostServices` it can read), when they have run (`ScriptsCompleted`), after each layout (`LayoutCompleted`) and when the layout is final (`LayoutFinished`), and when the document is closed (`Closed`). Subscribing to the layout events keeps the script document live, as a post-layout function does. Each object serves one document. The `Log` object is made this way, and so are PeachPDF's `PDF` object and `Prince.failStatus`. An object named like a global that already exists (`Prince`) adds its members to it instead of replacing it.

## Options

`JintScriptHost` takes a `JintScriptOptions`:

| Option | Default | Meaning |
|---|---|---|
| `ScriptTimeout` | 5 s | The longest one script (or timer or event callback) may run. |
| `MaxRecursionDepth` | 400 | How deep a script's calls may nest. |
| `MemoryLimitBytes` | 1 GiB | The most memory a document's scripts may allocate. |
| `MaxVirtualTime` | 10 s | How much virtual time the timers may take to settle; later timers never fire. |
| `MaxCallbacks` | 10,000 | The most timer and frame callbacks one document runs. |
| `LoadExternalScripts` | true | Fetch and run `<script src>` through the document's resource loader. |
| `RunModuleScripts` | false | Run `type="module"` scripts as ordinary scripts (there is no `import`). |
| `Logger` | none | An [`ILogger`](https://learn.microsoft.com/en-us/dotnet/api/microsoft.extensions.logging.ilogger) (from `Microsoft.Extensions.Logging.Abstractions`) that receives everything the scripts say and everything that goes wrong; see below. |
| `RunAuthorScripts` | true | Run the document's own `<script>` elements. Set it to false to run only `UserScripts`. |
| `UserScripts` | empty | Scripts (`UserScript(name, code)`) the host supplies; they run in order before the document's own scripts, whether or not those run. |
| `PrinceCompatibility` | true | Also offer the `Log` object (below) that other print engines give their scripts. |
| `KeepAliveForInput` | false | Keep the scripts live after they have run, so a screen can deliver clicks and keys to them (see [On a screen](#on-a-screen)). |

A script that fails is logged and skipped; the document still loads with whatever the scripts did before.

## On a screen

A document that is shown rather than printed (an `HtmlView`, or any host built on `HtmlDocument`) can send what the user does to its scripts. Set `KeepAliveForInput` and call
`HtmlDocument.DispatchScriptInputAsync(element, input, canvas)` for a click or a key (`ScriptInput`): the scripts get the event (trusted, bubbling and cancelable), and when none
cancels it the document does what a browser does with it. A click on a link whose address is a script runs the script; a click on any other link, or Enter on a focused link, comes back in
the result's `Navigations` (address, `target`, `rel`) for the host to follow, open in another view, or ignore. When the scripts changed the document it is loaded and laid out again, and
`DocumentChanged` says so; the view then repaints. An element a script focuses with `focus()` has the document's focus, so its `:focus` rules paint. `HtmlDocument.AcceptsScriptInput` says
whether a document can take input this way. `PeachBrackets.Avalonia`'s `HtmlView` delivers clicks this way; keys, and the other views, do not yet.

A script that scrolls the page (`window.scrollTo`, `scroll` and `scrollBy`, with a pair of numbers or an options object; `scrollX`, `scrollY`, `pageXOffset` and `pageYOffset` read back what it asked for) does not scroll
anything itself, because the page is scrolled by the host that shows it. The request is kept: `HtmlDocument.RequestedScroll` is the corner it asked for, in points, and a host carries it out by
reporting that corner with `SetViewport` and drawing the page moved by it. The request is made while the scripts run, before layout, and is read after it; a script that scrolls after the page
has loaded is not yet reported.

## Logging

All script output goes to `JintScriptOptions.Logger`; with none set it is discarded. `console.log` and `console.info` are logged at `Information`, `console.warn` at `Warning`, `console.error` and a failed `console.assert` at `Error`, and `console.debug` and `console.trace` at `Debug`. A script that throws, fails to parse, hits a limit or cannot be fetched is logged at `Error` under `ScriptLogEvents.ScriptFailed` or `ScriptLoadFailed`. When the scripts stop, `ScriptLogEvents.PendingWork` says what the page was left waiting for: timers past the virtual time limit, requests and images not answered, and the last events delivered (information level when work is left, debug otherwise). The `Log` object offers `Log.debug`, `Log.info`, `Log.warning` and `Log.error` at the matching levels, and `Log.data(name, value)`, which passes a named value to the process that runs the document: it is an `Information` entry under `ScriptLogEvents.Data` whose state is a `ScriptDataEntry` (a list of the `name` and `value` pairs a structured logger records).

`peachpdf --script=FILE` (repeatable) runs a file as a user script; used alone it leaves the document's own scripts off, and with `--enable-scripting` both run. The CLI writes script output to its log: standard error with `--verbose` or `--debug` (warnings and errors always), and the `--log` file.

## The DOM scripts see

- **`window`**: `document`, `location`, `navigator`, `history`, `console`, `performance`, timers and animation frames, `getComputedStyle`, `matchMedia`,
  `atob`/`btoa`, `CSS.supports`, `innerWidth`/`innerHeight` and `screen` (the viewport the host laid the page out for, in CSS pixels: the sheet's width and `ViewportHeightPoints`, or 600 high when the host did not pin one), `MutationObserver`, `getSelection`, `IntersectionObserver` and `ResizeObserver` (see below), and an inert `PerformanceObserver` constructor.
  `localStorage` and `sessionStorage` keep their items for as long as the document lives (nothing is written anywhere), `crypto.getRandomValues` and
  `crypto.randomUUID` draw on the platform's cryptographic generator, and `performance.timing` answers the legacy navigation timing with the start of the virtual clock.
- **`document`**: `documentElement`, `head`, `body`, `title`, `readyState`, `currentScript`, `getElementById`, `getElementsByTagName`/`ClassName`/`Name`,
  `querySelector(All)`, `createElement`, `createTextNode`, `createDocumentFragment`, `importNode`, `write`, `fonts.ready`, `domain` (the host of an `http` or `https` page) and `cookie` (the cookies the page's own scripts set, read back; see Limits).
- **Nodes and elements**: navigation (`parentNode`, `children`, `firstChild`, `nextElementSibling`...), `appendChild`, `insertBefore`, `removeChild`,
  `replaceChild`, `append`, `prepend`, `before`, `after`, `remove`, `replaceWith`, `cloneNode`, `contains`, `textContent`, `innerHTML`, `outerHTML`,
  `insertAdjacentHTML`/`Element`/`Text`, attributes (`getAttribute`, `setAttribute`, `removeAttribute`, `toggleAttribute`, `dataset`, and the common
  reflected properties such as `id`, `className`, `href`, `src`, `value`, `hidden`, `disabled`), `classList`, `style` (any property, by camel-case or CSS
  name, with `setProperty` and `cssText`), `matches`, `closest`.
- **Layout reads**: `getBoundingClientRect`, `offsetWidth`/`Height`/`Left`/`Top`, `clientWidth`/`Height`, `scrollWidth`/`Height` and `getComputedStyle` read
  the document **as the script has left it so far**: the first read after a change lays the document out again (once per batch of changes, however many
  changes there were). PeachPDF supplies the canvas to measure on; a host using PeachBrackets directly sets `HtmlDocumentOptions.MeasuringCanvasFactory`,
  and without it layout reads answer zero and computed styles come from the element's own `style` attribute.
- **Canvas surfaces**: with `HtmlDocumentOptions.CanvasSurfaces` set, each `<canvas>` keeps a bitmap of the backend the measuring canvas belongs to (`Canvas.CreateOffscreenSurface`: on the
  graphics device for Win2D), draws into it as the script draws, reads `getImageData` and `toDataURL` from it, and is shown as that bitmap rather than by playing the whole drawing again at every
  paint. For a host that shows the page on a screen; the default keeps the drawing as a recording that a PDF or SVG plays as vector content. A backend with no bitmap to give keeps the recording whatever
  the option says.
- **Node kinds**: comments, processing instructions, CDATA sections (XML documents) and document types are nodes (`createComment`, `createProcessingInstruction`, `createCDATASection`, `implementation.createDocumentType`, `document.doctype`); attributes are `Attr` nodes (`attributes`, `getAttributeNode`, `setAttributeNode`, `createAttribute`) with the namespaced methods (`setAttributeNS`, `getAttributeNS`, `lookupNamespaceURI`...).
- **Other documents**: `document.implementation.createHTMLDocument`/`createDocument`, `new Document()`, `DOMParser` (HTML and XML), an `<iframe>`'s `contentDocument` (loaded from its `src` through the document's network when a script first asks), and moving nodes between documents with `adoptNode`, `importNode` or any insertion. The documents share the page's resource loader and are never laid out.
- **Live lists**: `childNodes`, `children` and `getElementsByTagName`/`ClassName`/`Name`/`TagNameNS`, `scripts`, `forms`, `images` and `links` follow the tree.
- **`MutationObserver`**: `childList`, `attributes` (with `attributeFilter` and old values), `characterData` and `subtree`, delivered on a microtask, with the transient observers that keep a removed subtree watched until then.
- **`Range` and `Selection`**: live ranges that follow insertions, removals and text changes, `extractContents`, `cloneContents`, `deleteContents`, `insertNode`, `surroundContents`, the comparison methods, and one document selection.
- **Events**: `addEventListener`/`removeEventListener`/`dispatchEvent` with capture, bubble, `once` and `handleEvent`; the `on<type>` properties; handler
  attributes (`onclick="..."`, and the body's `onload`); `Event`, `CustomEvent` and the other event constructors; `DOMContentLoaded` and `load`. At the
  target the capture listeners run before the others, and an event goes through [shadow trees](#shadow-dom) as the DOM Standard says.
- **Shadow DOM**: see [below](#shadow-dom).

### Shadow DOM

`element.attachShadow({ mode, delegatesFocus, slotAssignment, clonable, serializable })` gives an element (an HTML element a shadow root can be attached
to: `div`, `span`, `p`, `section`, the headings and the like, or an autonomous custom element name) a **shadow tree**. The tree is what is laid out and
painted in place of the host's children, and the host's own children (its *light* children) go where a `<slot>` of the tree takes them.

- **`ShadowRoot`** (`mode`, `host`, `delegatesFocus`, `slotAssignment`, `clonable`, `serializable`, `innerHTML`, `setHTMLUnsafe`, `getHTML`, `getElementById`,
  `querySelector(All)` and the other parent operations) and `element.shadowRoot` (`null` for a closed one). `<template shadowrootmode="open|closed">` in the
  page, or in markup given to `setHTMLUnsafe`/`parseHTMLUnsafe` (not `innerHTML`), makes a declarative shadow root; `attachShadow` on its host takes it over
  emptied. `getHTML({ serializableShadowRoots, shadowRoots })` writes shadow trees back as declarative templates.
- **Slots**: `slot.assignedNodes({ flatten })`, `assignedElements`, `node.assignedSlot` and the `slot` attribute; a node goes to the first slot of the tree
  named by its `slot` attribute (text goes to the unnamed one), a slot with nothing assigned shows its fallback content, and a light child no slot takes is
  not shown. A slot is `display: contents`. `slotAssignment: 'manual'` with `slot.assign()` works, and a slot whose assigned nodes change gets a `slotchange`
  event (bubbling, not composed) on a microtask after the change.
- **Templates and cloning**: `template.content` is a fragment (a template has no children; `innerHTML` sets the content). `cloneNode` of a host clones a clonable shadow
  root with it; a shadow root itself cannot be cloned, imported or adopted. `compareDocumentPosition` puts a shadow tree before its host's light children.
- **Focus**: `document.activeElement` is the host of a focused element inside a shadow tree, and `shadowRoot.activeElement` the element itself.
- **Style sheets**: `CSSStyleSheet` (`new CSSStyleSheet({ media, disabled })`, `replaceSync`, `replace`, `insertRule`, `deleteRule`, `cssRules`, `media`, `disabled`) and the rules a sheet holds (`CSSStyleRule`
  with a live `style`, `CSSMediaRule`, `CSSSupportsRule`, `CSSContainerRule`, `CSSLayerBlockRule`, `CSSImportRule`, `CSSFontFaceRule`, `CSSKeyframesRule`, `CSSPageRule` and the others), all faces over the
  `CssStyleSheet` and `CssRule` objects of `PeachBrackets.Dom`, so C# can do everything a script does. `adoptedStyleSheets` on a document or a shadow root is applied after the sheets the tree
  holds, and a change to an adopted sheet styles the document again. `document.styleSheets` and `style.sheet` give the sheet of each `style` element, and a change to it applies to the cascade. `@import` in a
  constructed sheet is dropped. The sheet of a `link` element is not among `styleSheets`, and `document.adoptedStyleSheets` returns a copy of the list (`push` on it does nothing: assign it).
- **Tree algorithms**: `getRootNode({ composed })`, a shadow-including `isConnected`, `contains` (which does not cross into a shadow tree) and the
  host-including ancestor checks of `appendChild` and the like. Query methods and `getElementById` of the document do not see into a shadow tree.
- **Events**: an event is dispatched along the *event path* through slots and out of a shadow tree to its host if it is `composed`, with `target` and
  `relatedTarget` retargeted for each listener, `composedPath()` hiding the inside of a closed tree, and `eventPhase` AT_TARGET on the host and on the
  inner target. User input (clicks, keys) is composed.
- **Style**: each shadow tree has its own style sheets, the `<style>` and `<link rel=stylesheet>` it contains, which style that tree and no other; the
  document's sheets do not reach into it. Inherited properties and custom properties cross the boundary. `:host`, `:host(<selector>)` and
  `:host-context(<selector>)` select the host from a sheet of its own tree, `::slotted(<selector>)` the nodes assigned to a slot, and `::part(<names>)`
  an element of a shadow tree that names the parts (with `exportparts`) from a sheet of the tree the host is in. Where the two trees disagree the outer
  context wins for normal declarations and the inner one for `!important`. `@font-face`, `@keyframes` and `@property` in a shadow tree's sheet are the
  document's.

## The network scripts see

`XMLHttpRequest`, `fetch`, `Request`, `Response`, `Headers`, `URL`, `URLSearchParams`, `Blob`, `File`, `FormData`, `FileReader`, `TextEncoder` and `TextDecoder` are provided. They are defined by a script bundle that is evaluated the first time a script names one of them, so a document that uses none pays nothing. Requests go to `HtmlDocumentOptions.ScriptNetwork` (an `IScriptNetwork`: method, URL, headers and body in, status, headers and body out); without one a script can only `GET` what the document's resource loader can fetch (with none of its own headers, so no `Origin`: a server that answers a cross-origin request with `Access-Control-Allow-Origin` only to the origin it was asked from fails the CORS check, and `POST` fails; a page that posts its ad bids or analytics needs a network of the host's own, which `HtmlView.ScriptNetwork` takes), and `data:` addresses are read in the package. Answers are delivered as timers: the virtual clock does not move past a request until its answer has arrived, so a script that waits for a response with a timer sees it. A synchronous `XMLHttpRequest` blocks the calling thread on the answer. `URL` parses host names with UTS #46 (non-transitional, from a table generated from the Unicode data), and `a` and `area` elements have the URL parts of their `href` (`protocol`, `host`, `pathname`, `search`, `hash`, `origin`...), resolved against the document's `<base href>`. `fetch` follows the Fetch standard's CORS rules for a request to another origin: `mode: "same-origin"` rejects it, `no-cors` answers an opaque response (type `opaque`, status 0, no body), and `cors` (the default) sends the page's `Origin`, makes a preflight `OPTIONS` request first when the method or a header is not CORS-safelisted (`Access-Control-Request-Method`/`-Headers`, `Accept: */*`), requires `Access-Control-Allow-Origin` (and `Access-Control-Allow-Credentials` with `credentials: "include"`) on the answer, and shows the script only the CORS-safelisted headers and those named by `Access-Control-Expose-Headers`. Redirects are followed by the script bundle hop by hop (at most 20): `manual` answers an `opaqueredirect` response, `error` rejects, `301`/`302` of a `POST` and `303` become a `GET` without the body, and each cross-origin hop is checked and preflighted again. Credentials are not modeled by the package (cookies are the network's business), and the HTTP cache modes are ignored. `ReadableStream` (with `tee`, `pipeTo`, `pipeThrough`, `values()`/async iteration and `from`), `WritableStream`, `TransformStream`, `TextEncoderStream`, `TextDecoderStream` and the queuing strategies are provided, following the Streams standard's algorithms (queues, `highWaterMark`/`size`, backpressure, the erroring state of a writable stream, and a pipe that finishes the writes in flight before it shuts down). Byte streams (`type: "bytes"`) have `ReadableByteStreamController`, `byobRequest`, `autoAllocateChunkSize`, `ReadableStreamBYOBReader` with `read(view, { min })`, and `respond`/`respondWithNewView`; `tee()` of a byte stream gives default-reader branches only. The form control model and the constraint validation API are provided: `input`, `textarea` and `select` values with the dirty flags and the value sanitization of each input type (including type changes), `checked` with radio groups, `form` and `form.elements`, `ValidityState` with all its flags, `willValidate`, `validationMessage`, `setCustomValidity`, `checkValidity`/`reportValidity` with the `invalid` event, `valueAsNumber`/`valueAsDate`, `stepUp`/`stepDown`, and the text selection API (`selectionStart`, `setSelectionRange`, `setRangeText`, the `select` event). No user edit ever happens, so `tooLong` and `tooShort` stay false, `badInput` is always false, and `:valid`/`:invalid` select nothing yet. The Popover API is provided: the `popover` attribute, `showPopover`/`hidePopover`/`togglePopover` with their validity checks and `beforetoggle`/`toggle` events (`ToggleEvent`), the stack of open `auto` and `hint` popovers, invoker buttons (`popovertarget`, `popovertargetaction`), light dismiss by click and the Escape key, and `:popover-open`; nothing is drawn in a top layer. `document.activeElement`, `focus()` and `blur()` follow the focusable-area rules and fire the focus events. A script inserted through `innerHTML` or the like never runs, as the standard says of fragment-parsed scripts. `BroadcastChannel` (channels of one name in this document hear each other), `atob`/`btoa` (the forgiving-base64 decode and the Latin-1 check) and `navigator.registerProtocolHandler`/`unregisterProtocolHandler` (the standard's checks; no handler is kept) are provided. `TextDecoder` reads UTF-8, UTF-16 (as the Encoding Standard decodes it, also in streaming mode), `x-user-defined`, the single-byte encodings and the CJK encodings (through the .NET code pages; ISO-8859-10, -14 and -16 are not available, and the multi-byte decoders differ from the standard in their error recovery). `MessageChannel` and `MessagePort` (both ends in this document; `onmessage` starts a port, messages are cloned and delivered as tasks) and `window.postMessage` (`targetOrigin` and the `{ targetOrigin, transfer }` form; the `message` event carries `ports`) are provided. `structuredClone` clones values, collections, buffers and views and transfers `ArrayBuffer`s, `MessagePort`s, `ReadableStream`s and `WritableStream`s; a transferred stream is carried by a port pair as the Streams standard's cross-realm algorithms describe (the original is locked and piped through), a `TransformStream` is not transferable, and there are no workers, frames with their own global, or other realms to send a message to. `Blob.stream()`, `response.body` and `request.body` are streams, a `ReadableStream` is accepted as a `Response`/`Request` body (an upload stream is read to its end before it is sent), and `formData()` reads `application/x-www-form-urlencoded` and `multipart/form-data` bodies, files included.

## Images scripts load

HTML elements have the properties of their interface that reflect content attributes, with the standard's rules for each type: strings, URLs (resolved against the document's base), booleans, integers (`long`, `unsigned long`, limited and clamped ones, with the `IndexSizeError` a limited setter throws), doubles, enumerated attributes (keywords matched without regard to ASCII case, with their missing and invalid defaults and nullable ones), `DOMTokenList` properties (`classList`, `relList`, `sandbox`, `htmlFor`...) and the nullable ARIA reflection (`role`, `ariaLabel`, `ariaBusy`...). The properties of an interface exist only on elements in the HTML namespace; `HTMLElement` and the other interfaces are provided for every HTML element name, and one made with `createElementNS` in another namespace is a plain `Element`. `innerText` and `outerText` are the text content, not the rendered text.

`Observable` (with `Subscriber`, `Observable.from`, the operators `map`, `filter`, `take`, `drop`, `flatMap`, `switchMap`, `inspect`, `catch`, `finally` and `takeUntil`, and the promise-returning `toArray`, `forEach`, `every`, `some`, `find`, `first`, `last` and `reduce`) and `EventTarget.when` are provided; an error a subscriber callback throws is reported with `reportError`, which dispatches an `error` event on the window. Event objects have the members of their interface (`MouseEvent.clientX`, `KeyboardEvent.key`...) with the types and defaults the standard gives them; listeners take the `passive` and `signal` options, and `touchstart`, `touchmove`, `wheel` and `mousewheel` listeners on the window, document, document element and body are passive unless the page says otherwise. Names follow the current DOM rules: an element or attribute name need only start with a letter, `:`, `_` or a non-ASCII character and avoid white space, `/` and `>`. Each document has its own `implementation`, and a processing instruction exposes its pseudo-attributes (`name="value"` pairs) as attributes. `document.characterSet` is the encoding the page declares in a `meta` element. An `iframe` loads its document when it is put in the page and fires `load` on the element. The HTML parser makes a processing instruction a comment, as the HTML standard says.

`XMLSerializer` serializes a node as XML the way the DOM Parsing standard describes (namespace declarations and prefixes worked out, `xmlns` attributes reconciled, void XHTML elements written `<br />`). `DOMParser` makes a `Document` (not an `XMLDocument`) whose `location` is `null`; an XML document that is not well formed is a document with one `parsererror` element, and `createElement` in a non-XHTML XML document makes an element with no namespace. `outerHTML` can be set, and `setHTMLUnsafe`, `appendHTMLUnsafe`, `prependHTMLUnsafe`, `beforeHTMLUnsafe`, `afterHTMLUnsafe`, `replaceWithHTMLUnsafe` and `Document.parseHTMLUnsafe` put markup in without sanitizing. `streamHTMLUnsafe` and the other `stream*HTMLUnsafe` methods return a `WritableStream` whose written text is parsed into the same place after each write (the whole text is parsed again each time, so a tag cut across two writes is seen only once complete). The sanitizing methods (`setHTML`, `appendHTML`...), shadow roots and script execution from inserted markup are not provided.

`audio` and `video` elements play through the document's [media provider](peachbrackets-media.md#script-media-elements); without one they fail as a type the browser cannot play (`networkState` 3, an `error` event, `MediaError` code 4, `play()` rejecting `NotSupportedError`).

`new Image(width, height)` makes an `img` element, and setting an `img` element's `src` or `srcset` (the property or `setAttribute`) loads it, as does an `img` already in the page. The image is fetched and decoded through the document's resource loader (data: addresses included, SVG too); the result is delivered the way a network answer is, before the virtual clock moves on, as a `load` or `error` event on the element. `complete`, `naturalWidth`, `naturalHeight`, `currentSrc`, `width`, `height` and `decode()` report it. The address is chosen as the HTML standard says: `srcset` is parsed with its error rules, `sizes` is read as CSS component values (comments, escapes, every length unit, `calc()`/`min()`/`max()`/`clamp()`, media conditions with the unknown-is-false logic), `<picture>` sources are tried in order by `type` and `media`, a `src` joins as a 1x candidate, and the smallest sufficient density wins, for a screen of pixel ratio 1 and a viewport 800 by 600 px (an `iframe`'s document uses the frame's size). Choosing happens as "update the image data": a relevant mutation (`src`, `srcset`, `sizes`, a `crossorigin` or `referrerpolicy` change of state while there is a source, a source before the image changing, the image entering or leaving a picture) queues it for after the current script, and the images a page starts with are loaded, with their events delivered, before the window's `load`. `crossOrigin`, `loading`, `decoding`, `referrerPolicy`, `fetchPriority`, `useMap` and `isMap` reflect; `crossOrigin`, `loading` and `fetchpriority` have no effect on the load, and an image a script loads is decoded only to learn its size: it is not drawn into anything (there is no canvas yet).

## Canvas 2D

A `<canvas>` is a replaced element as large as its `width` and `height` attributes (300 by 150 CSS pixels by default), and `getContext('2d')` gives scripts a `CanvasRenderingContext2D`: `save`/`restore`/`reset`, the transform methods, `fillStyle` and `strokeStyle` (colors and linear, radial and conic gradients), line settings with dashes, `globalAlpha`, `globalCompositeOperation` (the blend modes and `lighter`), shadows, paths (`arc`, `arcTo`, `ellipse`, `rect`, `roundRect`, Bezier curves, `Path2D`), `fill`, `stroke`, `clip`, the rectangle methods, `drawImage` (a loaded `img` or another canvas), `fillText`/`strokeText`/`measureText`, and `imageSmoothingEnabled`.

Every call is recorded and replayed onto the page's canvas, so a PDF or SVG gets the shapes and text as **vector content**, scaled from the bitmap's size to the box's. What a script draws before layout is what the box shows; a canvas drawn on by a timer or a post-layout function after the document has been laid out is not repainted.

Pixels can be read and written: `getImageData`, `putImageData`, `createImageData`, `ImageData`, `toDataURL`, `toBlob` and `convertToBlob` (PNG, JPEG or WebP by the type asked for, with `quality` for the last two; PNG keeps the canvas's color space in the file and the precision of a `float16` canvas, JPEG and WebP are written with the sRGB curve), `isPointInPath`/`isPointInStroke`, `createImageBitmap` (a blob, image, canvas or `ImageData`) and `OffscreenCanvas` (no workers). Reading a canvas replays its drawing onto a bitmap, so text drawn with a font from another backend may not show in it. Elements with an `id` are properties of `window`. An image drawn on a canvas is read in the color space its file declares (a Display-P3 PNG, an Adobe RGB JPEG, an HDR AVIF) and converted into the canvas's, and an `img` is turned upright by the orientation its file records, as `createImageBitmap` does unless `imageOrientation` is `none`. An object URL made with `URL.createObjectURL` is an address like any other: an image, a style sheet, a font or a script loads from it, through `BlobUrlStore` (`BlobUriNetworkLoader` in PeachPDF puts it ahead of the configured loader, as it does for `data:`).

The Porter-Duff compositing modes (`source-in`, `source-out`, `source-atop`, `destination-over`, `destination-in`, `destination-out`, `destination-atop`, `copy`, `xor`) and `clearRect` of part of the canvas are drawn as a layer over the canvas composited with the operator, so a screen backend does them natively and on the GPU where it has one (a Win2D canvas that is not a composer's, and one inside an open geometry clip, cannot yet, and draws the shape as `source-over`). A PDF or SVG has no such operators, so a canvas that uses one is placed in it as an image; a canvas that does not stays vector. `createPattern` (an image or another canvas; `repeat`, `repeat-x`, `repeat-y`, `no-repeat`) fills a shape by drawing the tile as often as the shape needs; a pattern's own `setTransform` and a pattern as a stroke or text paint are not done. `getContext("2d", settings)` takes and reports `alpha`, `desynchronized`, `willReadFrequently`, `colorSpace` (`srgb`, `display-p3` and their linear forms), `colorType` and `toneMapping`; the canvas keeps its pixels as sRGB, so `colorSpace` shows in the `ImageData` a script reads and writes (converted at `getImageData` and `putImageData`) but colors outside the sRGB gamut are clipped when drawn, and `alpha: false` does not paint an opaque black background. `getTransform` returns a `DOMMatrix`, `setTransform` takes one, and `DOMMatrix`, `DOMMatrixReadOnly`, `DOMPoint`, `DOMRect` (and their read-only forms) are provided, as is a `DOMRect` from `getBoundingClientRect`.

`beginLayer()` and `endLayer()` draw a group that is composited once with the alpha, operator, shadow and filter the context had when the layer opened (inside it they start over); while a layer is open the canvas cannot be read back, and a `restore()` cannot reach past it. `filter` takes a CSS filter list (`blur()`, `brightness()`, `contrast()`, `drop-shadow()`, `grayscale()`, `hue-rotate()`, `invert()`, `opacity()`, `saturate()`, `sepia()`, and `url(#id)` naming an SVG `filter` element in an inline `svg` of the page, which the page's own style rules also apply to) or a `CanvasFilter` (`gaussianBlur`, `colorMatrix`, `componentTransfer`, `convolveMatrix`, `dropShadow`, `turbulence`); a layer's `filter` option takes the same. A filter of effects is applied by the canvas it is drawn on (on the GPU on a screen backend that can); one with a `url()` filter is run over the pixels. The canvas is not tainted by what a filter reads, so none of the `:visited` or cross-origin `feImage` tainting rules apply.

Text is shaped with the font's own metrics: `font` is the CSS shorthand (read and given back as a canvas does, with relative sizes resolved against the canvas element's own font), `letterSpacing`, `wordSpacing`, `fontKerning`, `fontVariantCaps` (small capitals are synthesized, capitals at 0.72 of the size, for a font that has none of its own), `lang` (it selects the font's language system for the shaping; `inherit` is the canvas element's `lang`, or the document element's for a canvas that is not in the page), `textAlign`, `textBaseline` and `direction` apply, and `measureText` reports the width, the ink's bounding box, the font's and the em square's ascent and descent and the baselines. `document.fonts.ready` settles once the `@font-face` fonts of the page's style sheets are registered and the faces a script asked to load (`new FontFace(...)`, from a CSS `src` or a buffer, then `load()` and `document.fonts.add`) have loaded, so a script can draw with them before the page is laid out. A `TextMetrics` answers `getTextClusters` (the characters as a person sees them, each with where its alignment point is), `getActualBoundingBox`, `getSelectionRects` and `getIndexFromOffset` over the line laid out in the text's directions, with the characters the font lacks drawn in another; `fillTextCluster`/`strokeTextCluster` draw one, and `shapeText` gives the same questions as a `ShapedText` (`glyphClusters`, `glyphRuns`, `positionToAdvance`, `advanceToPosition`, `selectionRects`, `actualBoundingBox`, with `fillGlyphRun(s)`/`strokeGlyphRun(s)`). `Range.getClientRects()`/`getBoundingClientRect()` of a range inside one text node and `document.caretPositionFromPoint()` answer from the laid-out text (needs the host's measuring canvas). A canvas with `content="drawable"` lays out its children for the script (`getBoundingClientRect` and friends answer for them), and `requestPaint()`, the `paint` event, `captureElementImage`, `getElementImageDefaultSize`, `getElementTransform`, `updateElementGeometry`, `clearElementGeometry` and the 2D context's `drawElementImage` draw a child that has a `drawable` attribute onto the canvas (what overlaps it on the page is drawn with it; `elementFromPoint`, `elementsFromPoint` and `getBoundingClientRect` follow the geometry a canvas gave an element, by its bounding box; the privacy rules about cross-origin content are not done yet). Not provided yet: `putImageData` does not replace pixels (it draws them over), `fontStretch` and `textRendering` are kept but do not change the drawing, variation selectors do not change an advance, and an image with an ICC profile (a Display P3 picture) is read as sRGB. A canvas keeps its pixels in its own color space (`display-p3`, `srgb-linear`, `display-p3-linear`: colors and pictures are converted into it when drawn), and a `colorType: "float16"` canvas keeps floating-point pixels, so a `color()` outside the sRGB gamut, or an `rgba-float16` `ImageData` above 1, survives drawing and `getImageData`; gradients, text, shadows and layer effects work on eight bits (see `.claude/accepted-gaps` for what that leaves).


## Dedicated workers

`new Worker(url, { name })` starts a dedicated worker: a second JavaScript engine with no document (`self`, timers, `fetch`, `importScripts`, `postMessage`, `OffscreenCanvas`,
`FontFace` and `self.fonts` are there; `document` and the DOM interfaces are not). The script is a classic one, loaded from an address or from a `blob:` or `data:` URL.
Messages are structured clones: values, collections, buffers, `Blob`/`File`, `ImageData`, errors, and, in the transfer list, an `ArrayBuffer`, an `ImageBitmap`, an `OffscreenCanvas`
(one that has no context) or an `ElementImage`; an OffscreenCanvas made by `transferControlToOffscreen` keeps working on the canvas element's children from the worker, whose geometry
changes reach the page as an `elementgeometryupdate` event. A worker is played on the page's own virtual clock, so a run is deterministic and uses no threads, and it ends with the page
(`terminate()` and `close()` stop one sooner). A script error in a worker reaches the page as an `error` event on the `Worker`. A `MessagePort` can be transferred into a worker (or between workers) and stays entangled with its peer wherever that is, so a channel can join the page and any number of workers.
Module workers, shared workers and service workers are not provided.

## Observers of layout

`IntersectionObserver` and `ResizeObserver` report what the layout gives: a target is looked at when it is observed, and then on a timer of the page's own clock that waits longer (to two seconds) each time nothing changed, so a callback runs as a task some while after the change that caused it, not between the layout and the next script. `IntersectionObserver` supports `root`, `rootMargin` and `threshold` and reports the target against the viewport (`innerWidth` by `innerHeight`) or the root element's box; it does not clip a target by the scroll containers between it and the root. `ResizeObserver` reports the content box (or the border box with `box: "border-box"`). Pages that load content when it comes into view (an ad slot, a lazy image) depend on the first of these.

## Limits

- A page's scripts run once at load. Nothing replays input into the document afterwards, so there is no pointer or keyboard event unless a script
  dispatches one itself.
- A document with scripts that changed it is styled from the tree they left. The HTML parser's repairs (an implied `<tbody>`, a `<p>` closed by a `<div>`)
  are not made again on a tree a script built, as in a browser. A page the scripts did not change keeps its own source.
- `<script type="module">` has no `import`; Web APIs outside the DOM (Web Animations, custom elements,
  constructed-sheet media) are not provided; `location` is inert, and `document.cookie` is a jar of the page's own scripts for the run: what a server sets with `Set-Cookie` is not in it, and nothing is sent with a request unless the network the host supplies sends it.
- Custom elements, `StaticRange` and `moveBefore` are not provided. Shadow DOM has no focus delegation (`delegatesFocus` is kept, not acted on), `ShadowRoot.styleSheets`,
  or `elementFromPoint` into a shadow tree, and a `Range` whose boundary is in a shadow tree is not shadow-aware. A document made by a script is never styled or laid out (`getComputedStyle` and `getBoundingClientRect` read the page only), has no `window` unless it is an iframe's, and fires no load events. A frame whose document has a `<script>`, or that is blank (a page writes its content into it), and whose `sandbox`, if any, has `allow-scripts`, gets its own engine, up to four frames deep, played from the page's loop on the one virtual clock as a worker is; a frame with none has a lighter window that knows its `parent`, `top` and `frameElement` and takes `postMessage`. Windows of different engines see each other through bridges that enforce the origin rules: a same-origin `contentWindow` is the real global, a cross-origin one allows only `postMessage`, `parent`, `top`, `self`, `window`, `frames`, `length`, `closed`, `opener`, `close`, `focus`, `blur` and `location`, and any other access throws a `SecurityError`; `contentDocument` is null across origins. A sandbox without `allow-same-origin` gives the frame an opaque origin. `postMessage` checks `targetOrigin` and delivers the sender's origin and `source`. `localStorage` and `sessionStorage` are shared by same-origin frames, and cookies follow the origin (opaque origins get a `SecurityError`). The page a frame paints is the frame's own live document, laid out as its scripts leave it (`document.write` into a blank frame runs the scripts written). What is not done: the page's `load` does not wait for a frame's timers; `SameSite` is stored but not enforced.

## Navigation

The page's `location` and `history` are live over `HtmlDocument.History` ([Session history](peachbrackets.md#session-history)). `history.pushState`/`replaceState` take a structured clone of the state and an address of the page's own origin (another origin is a `SecurityError`); `back`, `forward` and `go` traverse the entries and fire `popstate`, plus `hashchange` when only the fragment differs. Setting `location.hash`, or assigning or replacing with an address that differs only in its fragment, adds (or replaces) an entry and fires `hashchange`. Setting the `location` of an iframe's window - `window.location = ...`, `location.href = ...`, `assign` or `replace`, from the frame itself or from the page around it, whatever its origin - loads that address in the frame; a script in the page can also read it back through `iframe.contentDocument.URL`. A form in a frame can be posted (`application/x-www-form-urlencoded`, `text/plain` or `multipart/form-data`, the last with the entries' text and no files): the frame's navigation is a `POST` request with the body, and a later navigation or a change of `src` is a `GET` again. A link with `target=_blank` opens a new window through the browsing context tree when the host listens for `AuxiliaryOpened` ([Opening windows](peachbrackets.md#opening-windows)). The state of a history entry (`history.state`, `popstate`) is kept on the entry as JSON text, so a page loaded again for an entry across documents reads it back (what JSON cannot hold is lost). `document.domain` can be set to a suffix of the host with two or more labels; two documents of one scheme that set the same value can reach each other's windows and documents; it does nothing in a document with `Origin-Agent-Cluster: ?1` or a cross-origin isolated page. `window.crossOriginIsolated` and `window.originAgentCluster` read the response headers, and `iframe.credentialless` reflects its attribute. A removed iframe's document gets `pagehide` and `unload`; `beforeunload` is delivered to a document that is navigated away, and its answer (a prompt) is not acted on.

Each document an iframe loads after its first gets a `load` event on the iframe element (a `location` change, a link or form, a `meta refresh`, or a script setting `src` or `srcdoc`); a navigation made before the first `load` event is covered by that event. A frame's `contentWindow` is one object for as long as the iframe lives; a navigation changes the window behind it. The document being left gets `pagehide` then `unload`, and the new one `pageshow` after its `load` (`persisted` is always false). A host that navigates a kept-alive page with `HtmlDocument.NavigateAsync`, `GoAsync` or `ReloadAsync` gives the page it leaves the same `pagehide` and `unload`, once the next page has been read. A click on a link in a frame follows its `target` the way a browser does: no target or `_self` loads in the frame, `_parent` in the frame around it, a name in the iframe of that `name`, and `_top` or `_blank` go to the host (a sandbox without `allow-top-navigation` keeps `_top` back). A form submitted in a frame (a click on its submit button, `requestSubmit()` or `submit()`) with `method=get` loads its action with the entries as the query, in the frame its `target` names; a sandbox without `allow-forms` stops it, and a `post` form is not followed. A `<meta http-equiv=refresh content="N; url=...">` in a frame loads that address after N seconds of the virtual clock (a refresh with no address and no delay is ignored). Going to another address in the page itself is the host's to load: the script only raises the `NavigationRequested` event.

## Security policies

The policies of [what a page may run and load](peachbrackets.md#what-a-page-may-run-and-load) reach scripts through the host: `script-src` and its element and attribute forms decide which scripts and handlers run (a blocked one fires `securitypolicyviolation`), a policy without `'unsafe-eval'` makes `eval` and `new Function` throw a `TypeError`, `connect-src` governs `fetch`, `XMLHttpRequest`, `WebSocket` and `EventSource`, and `Referrer-Policy` shapes the `Referer` they send. A frame's `allow` attribute and `Permissions-Policy` are read back through `document.permissionsPolicy` (`allowsFeature`, `allowedFeatures`) and the older `document.featurePolicy`. A frame's `sandbox` without `allow-scripts` runs none.

## Cookies

`PeachBrackets.Cookies.CookieJar` (`HtmlDocumentOptions.CookieJar`, `HtmlDocument.CookieJar`) holds cookies for scripted and unscripted use alike: it matches by RFC 6265 rules (host-only or `Domain`, path, `Secure`, `Max-Age` before `Expires`), hides `HttpOnly` cookies from script, and does not let a script set another host's domain. `GetCookieHeader` and `StoreResponseCookies` are for a network loader (`HttpClientNetworkLoader.CookieJar` uses them), and `CreateStore(Uri)` returns a `CookieStore`, the C# form of the [Cookie Store API](https://developer.mozilla.org/en-US/docs/Web/API/Cookie_Store_API) (`GetAsync`, `GetAllAsync`, `SetAsync`, `DeleteAsync`, `Change`). With scripting on, `document.cookie`, `cookieStore` and `CookieChangeEvent` read and write the same jar.

## Testing

Besides its unit tests, the package is checked against **real React 18**: a smoke test renders a component tree and runs a component with state, an
effect timer and a click through React's delegated event system, in the Jint host. The two React UMD builds are fetched once into
`~/.peachbrackets-react` (never committed), and the test skips when they cannot be fetched.

## Testing against web-platform-tests

The WPT runner's `--scripting` option runs the reftests that need script with this package, and its `--testharness` option runs the testharness.js tests of the DOM standard (`dom/`) through it, counting passing subtests against a floor; see [Testing](testing.md). The DOM interfaces that exist because those tests asked for them are `DOMException` with its legacy codes, `NodeList`, `HTMLCollection`, character data (`substringData`, `splitText`...), `compareDocumentPosition`, `createElementNS`, `DOMTokenList` to the standard's rules, `AbortController`/`AbortSignal`, `NodeFilter`, `TreeWalker`, `NodeIterator`, and `document.createEvent`/`initEvent`.

### Windows

`window.open(url, target, features)` follows the browsing context rules: a `target` naming a frame or an opened window navigates that one and returns its window; otherwise a new auxiliary context is opened (null is returned when the sandbox lacks `allow-popups`) and one of two things happens. When the host listens for `BrowsingContext.AuxiliaryOpened` (the WinUI view's `WindowRequested`) it shows the window and loads the page, and the script gets a window that reports `closed`, `name` and `location.href` and can be closed; a page the host loads into the opened context (`HtmlDocumentOptions.BrowsingContext`) sees the page that opened it as `window.opener` and its `name`. Without such a handler the opened page is loaded by the engine into a document of its own (its response headers, sandbox and `Cross-Origin-Opener-Policy` applied) with a script engine the opener's engine drives, and the script gets the real window of that page - one object whatever the page navigates to, the walled stand-in when its origin differs - whose document it can read and write, whose `postMessage` it can use and whose `opener` is the page. `noopener` and `noreferrer` in the features leave the new window with no `opener` and make `open` return null; an opened page whose opener policy does not match the opener's is cut off from it and the opener's reference reports `closed`. `window.close()` closes an auxiliary window. A popup is not painted.
