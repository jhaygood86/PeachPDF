# The PeachBrackets DOM

`PeachBrackets.Dom` is the document tree: the nodes a page is made of, as the [DOM Standard](https://dom.spec.whatwg.org/) and the [HTML Standard](https://html.spec.whatwg.org/) define them, with the names, structure and rules the standard gives them, in C# form. A parser builds it, a script changes it, and the engine reads it to make the boxes that are laid out and painted. **It is one live tree**: there is never a second copy of the document, and the layout tree is built from it and kept in step with it.

The rule the package is built by is that nothing a script can do to the document is out of reach of C#. The JavaScript host (`PeachBrackets.Scripting`) is a binding over this API and nothing else, so every behavior below is available to a .NET caller with no script engine at all.

```csharp
using PeachBrackets.Dom;

var document = new Document();
var html = document.CreateElement("html");
document.AppendChild(html);

var p = document.CreateElement("p");
p.SetAttribute("class", "note");
p.AppendChild(document.CreateTextNode("Hello"));
html.AppendChild(p);

p.AddEventListener("click", e => Console.WriteLine("clicked"));
document.Mutated += record => Console.WriteLine($"{record.Kind} on {record.Target.NodeName}");
p.TextContent = "Hello, world";   // ChildList on P
```

To parse markup, use [`DomParser`](https://developer.mozilla.org/docs/Web/API/DOMParser) (`ParseFromString`) or `Document.ParseHtmlUnsafe`. `HtmlDocument` (see [PeachBrackets](peachbrackets.md)) lays a document out and paints it.

## What is there

| Area | Types | The standard's |
|---|---|---|
| Tree | `Node`, `Document`, `DocumentFragment`, `DocumentType`, `Element`, `CharacterData`, `Text`, `CDataSection`, `Comment`, `ProcessingInstruction`, `Attr`, `NamedNodeMap` | [Node](https://developer.mozilla.org/docs/Web/API/Node) and its subtypes: the tree, attribute and document operations with the standard's rules (inserting a node moves it out of its old parent, a fragment inserts its children, a document holds one element and one document type, an HTML element in an HTML document has a lower-case local name). `Document.CreateElement`, `ImportNode`, `AdoptNode`, `Node.CloneNode`, `GetElementById`, `Title`, and the `Append`, `Prepend`, `Before`, `After`, `ReplaceWith` and `ReplaceChildren` conveniences |
| Selectors and markup | `Element.QuerySelector`, `QuerySelectorAll`, `Matches`, `Closest`, `InnerHtml`, `OuterHtml`, `GetHtml`, `SetHtmlUnsafe`, `InsertAdjacentHtml`, `XmlSerializer`, `DomParser` | [Selectors](https://developer.mozilla.org/docs/Web/API/Document_object_model/Locating_DOM_elements_using_selectors), [innerHTML](https://developer.mozilla.org/docs/Web/API/Element/innerHTML), [DOMParser](https://developer.mozilla.org/docs/Web/API/DOMParser), [XMLSerializer](https://developer.mozilla.org/docs/Web/API/XMLSerializer). The selector engine is the one the cascade uses, so a query answers as a rule would |
| Events | `EventTarget`, `Event`, `CustomEvent`, `UIEvent`, `MouseEvent`, `KeyboardEvent`, `FocusEvent`, `ToggleEvent`, `EventListener`, `AddEventListenerOptions`, `Window` | [EventTarget](https://developer.mozilla.org/docs/Web/API/EventTarget): `AddEventListener` (capture, once, passive, signal), `RemoveEventListener`, `DispatchEvent`, with capture/target/bubble propagation across shadow trees and slots, `stopPropagation`, `preventDefault` and the activation behavior of links, buttons, inputs and popover invokers |
| Observing | `MutationObserver`, `MutationRecord`, `MicrotaskQueue`, `TaskQueue`, `Document.Mutated` | [MutationObserver](https://developer.mozilla.org/docs/Web/API/MutationObserver): records are batched and delivered from `Document.Microtasks`; `Document.Tasks` is the standard's "queue an element task" (the `toggle`, `close` and `select` events) |
| Ranges and selection | `Range`, `StaticRange`, `AbstractRange`, `Selection`, `TreeWalker`, `NodeIterator`, `NodeFilter` | [Range](https://developer.mozilla.org/docs/Web/API/Range), [Selection](https://developer.mozilla.org/docs/Web/API/Selection), [TreeWalker](https://developer.mozilla.org/docs/Web/API/TreeWalker): live ranges follow the tree as it changes |
| Shadow trees | `ShadowRoot`, `ShadowRootInit`, `Element.AttachShadow`, `Assign`, `AssignedNodes`, `AssignedElements`, `AssignedSlot` | [Shadow DOM](https://developer.mozilla.org/docs/Web/API/Web_components/Using_shadow_DOM): open and closed roots, declarative roots (`SetHtmlUnsafe`, the parser), named and manual slot assignment, `slotchange` |
| Style sheets | `CssStyleSheet`, `CssRuleList`, `CssRule` and its subtypes (`CssStyleRule`, `CssMediaRule`, `CssImportRule`, `CssFontFaceRule`, `CssKeyframesRule`, `CssSupportsRule`, `CssContainerRule`, `CssLayerBlockRule`, `CssPageRule`, `CssPropertyRule`, ...), `CssStyleDeclaration`, `MediaList`, `StyleSheetList`, `DomTokenList` | The [CSS Object Model](https://developer.mozilla.org/docs/Web/API/CSS_Object_Model): `Document.StyleSheets`, `AdoptedStyleSheets` (on documents and shadow roots), `Element.Sheet`, `Element.Style` (the `style` attribute), `Element.ClassList`, `Document.GetComputedStyle`. A sheet is a shared object, so adopting one costs no re-parse |
| Forms | `Element.Value`, `Checked`, `Selected`, `Options`, `SelectedIndex`, `Form`, `FormElements`, `RadioGroup`, `SelectText`, `SetSelectionRange`, `SetRangeText`, `CheckValidity`, `ReportValidity`, `SetCustomValidity`, `Validity` (`ValidityState`), `StepUp`, `StepDown`, `ValueAsNumber`, `FormValues` | The [HTML forms](https://developer.mozilla.org/docs/Learn_web_development/Extensions/Forms) model: form owners, value sanitization, constraint validation, the text selection of a text control |
| Interaction | `Element.Focus`, `Blur`, `IsFocusable`, `Document.FocusedElement`, `ActiveElement`, `ShowPopover`, `HidePopover`, `TogglePopover`, `Popover`, `PopoverTargetElement`, `Show`, `ShowModal`, `Close`, `RequestClose`, `ReturnValue` | [Focus](https://developer.mozilla.org/docs/Web/API/HTMLElement/focus), the [Popover API](https://developer.mozilla.org/docs/Web/API/Popover_API), [`<dialog>`](https://developer.mozilla.org/docs/Web/API/HTMLDialogElement): focusable areas, light dismiss, the popover and modal stacks, and the `beforetoggle`, `toggle` and `close` events |
| Scripts | `Document.CurrentScript`, `RunScriptsAsync`, `IScriptExecutor` | The [script processing model](https://html.spec.whatwg.org/multipage/scripting.html): ordering, async and defer, "already started", `load` and `error`. The DOM runs it; the host supplies only the executor that runs a classic or module script |

## Differences from the JavaScript API

The standard is written for JavaScript; the members are the standard's, adapted to C#:

- Names are PascalCase, accessors are properties, and an absent node is `null`.
- A list of nodes is an `IReadOnlyList<Node>`. `ChildNodes` is a live view of the node's own list; `Children`, `GetElementsByTagName` and `GetElementsByClassName` return a list made when you ask, not a live collection.
- Namespaces are the standard's: `Document.CreateElementNS`, `Element.SetAttributeNS`/`GetAttributeNS`/`HasAttributeNS`, `GetElementsByTagNameNS` (on `Document` and `Element`, `*` matching any), and `Node.LookupNamespaceUri`/`LookupPrefix`/`IsDefaultNamespace`, which walk up to the element that declares the name. The engine lays out an element by its namespace as well as its name, in HTML and XHTML pages alike: a `<img>` or `<math>` made in another namespace is a plain box, not an image or a formula.
- An event listener is an `EventListener` (with `AddEventListenerOptions`) or an `Action<Event>`; there is no `handleEvent` convention to detect.
- Changes are observed with `MutationObserver` as in the standard, or with the `Document.Mutated` event, which raises a `MutationRecord` for every change as it happens and is not batched.
- What the standard queues as a microtask or a task is queued on `Document.Microtasks` and `Document.Tasks`, which do nothing until the host runs them: a document made with `new Document()` runs nothing by itself. Set each queue's `Scheduler` to be told when work is waiting, and call `PerformCheckpoint()` or `RunPending()`; a document loaded by `HtmlDocument` is driven by that.
- `Text` is also the name of the `PeachBrackets.Text` namespace of the engine, so code that is itself inside a `PeachBrackets.*` namespace writes `Dom.Text`.

## Shadow trees and templates

`Element.AttachShadow(new ShadowRootInit(ShadowRootMode.Open))` attaches a `ShadowRoot` to an element that can host one (the standard's list of names, or a valid custom element name). `Element.ShadowRoot` returns an open root and `null` for a closed one; a closed root is reachable only by the code that attached it, from C# as from JavaScript. A `template` element made by `Document.CreateElement` holds its children in `Element.Content`, not among its own children, and a `template` with `shadowrootmode` in parsed markup attaches a declarative shadow root to its parent.

## The DOM and the layout

A loaded page has one document. Layout does not copy it: the boxes are made from it, and a change to it (a script, `SetAttribute`, `AppendChild`) is followed in the boxes that exist, without a reload, when what changed can be applied in place, and by remaking the affected part of the box tree from the DOM when it cannot. What the page looks like after a change is what a fresh load of the changed document looks like.

The style of each element is made from the element itself: the style rules that match it are found with the same selector engine the queries use, the declarations are applied to a style that holds the element's computed values, and the box takes that style. `Document.GetComputedStyle(element)` reads it. See the [architecture](architecture.md) for the cascade.

## What is not here

- Custom elements (`customElements`), and the `Observable` interface.
- An `<iframe>`'s content document is loaded, laid out and painted by `HtmlDocument` (see [PeachBrackets](peachbrackets.md)); the DOM package itself only models the element and its `contentDocument` when a script host supplies one.
- The DOM has no network: `fetch`, `XMLHttpRequest`, workers and storage belong to the script host (`PeachBrackets.Scripting`), which asks its embedder for them.
- Scripts need `PeachBrackets.Scripting`; with no script host, `<script>` elements are parsed and kept in the tree and never run.

See [the scripting guide](peachbrackets-scripting.md) for the JavaScript host and for the web-platform-tests it runs.

## Form submission

`Element.RequestSubmit(submitter)` (a `form` element) validates the controls unless `novalidate`/`formnovalidate`, fires a cancelable `submit` event, and raises `Document.FormSubmitted(form, submitter)`; clicking a submit button does this, and `Element.Submit()` raises the event directly. `Element.ConstructEntryList(submitter)` is the name/value list a submission sends (disabled and nameless controls, unchecked boxes and file inputs left out). What the submission means is the host's to decide.
