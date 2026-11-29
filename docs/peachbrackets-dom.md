# The PeachBrackets DOM

`PeachBrackets.Dom` is the document tree: the nodes a page is made of, as the [DOM Standard](https://dom.spec.whatwg.org/) defines them, with the names, structure and rules the standard gives them, in C# form. A parser builds it, a script changes it, and the engine reads it to make the boxes that are laid out and painted.

```csharp
using PeachBrackets.Dom;

var document = new Document();
var html = document.CreateElement("html");
document.AppendChild(html);

var p = document.CreateElement("p");
p.SetAttribute("class", "note");
p.AppendChild(document.CreateTextNode("Hello"));
html.AppendChild(p);

document.Mutated += record => Console.WriteLine($"{record.Kind} on {record.Target.NodeName}");
p.TextContent = "Hello, world";   // ChildList on P
```

## What is there

| Type | The standard's |
|---|---|
| `Node` | [Node](https://developer.mozilla.org/docs/Web/API/Node): `NodeType`, `NodeName`, `OwnerDocument`, `ParentNode`, `ParentElement`, `ChildNodes`, `FirstChild`, `LastChild`, `PreviousSibling`, `NextSibling`, `IsConnected`, `TextContent`, `AppendChild`, `InsertBefore`, `RemoveChild`, `ReplaceChild`, `Remove`, `CloneNode`, `Contains`, `GetRootNode`, `CompareDocumentPosition`, `IsEqualNode` |
| `Document` | [Document](https://developer.mozilla.org/docs/Web/API/Document): `DocumentElement`, `Doctype`, `Head`, `Body`, `CompatMode`, the `Create…` factories, `ImportNode`, `AdoptNode`, `GetElementById`, `GetElementsByTagName` |
| `Element`, `Attr` | [Element](https://developer.mozilla.org/docs/Web/API/Element): `NamespaceURI`, `Prefix`, `LocalName`, `TagName`, `Id`, `ClassName`, the attribute methods (`GetAttribute`, `SetAttribute`, `SetAttributeNS`, `RemoveAttribute`, `ToggleAttribute`…), `Children` and the element-only navigation, `AttachShadow`, `ShadowRoot`, `Content` (of a `template`), `GetElementsByTagName`, `GetElementsByClassName` |
| `CharacterData`, `Text`, `CDataSection`, `Comment`, `ProcessingInstruction` | [CharacterData](https://developer.mozilla.org/docs/Web/API/CharacterData) and its subtypes: `Data`, `Length`, `AppendData`, `SubstringData`, `ReplaceData` |
| `DocumentType`, `DocumentFragment`, `ShadowRoot` | [DocumentType](https://developer.mozilla.org/docs/Web/API/DocumentType), [DocumentFragment](https://developer.mozilla.org/docs/Web/API/DocumentFragment), [ShadowRoot](https://developer.mozilla.org/docs/Web/API/ShadowRoot) |
| `MutationRecord` | [MutationRecord](https://developer.mozilla.org/docs/Web/API/MutationRecord), raised by `Document.Mutated` |
| `DomException` | [DOMException](https://developer.mozilla.org/docs/Web/API/DOMException): `Name` is the standard's error name |

The rules are the standard's: inserting a node moves it out of its old parent, a fragment inserts its children, a node cannot go inside itself, a document holds one element and one document type with the type first, an HTML element in an HTML document has a lower-case local name and an upper-case `TagName`, and a prefix needs a namespace. A rule that is broken throws a `DomException` with the standard's name (`HierarchyRequestError`, `NotFoundError`, `InvalidCharacterError`, `NamespaceError`...).

## Differences from the JavaScript API

The standard is written for JavaScript; the members are the standard's, adapted to C#:

- Names are PascalCase, accessors are properties, and an absent node is `null`.
- A list of nodes is an `IReadOnlyList<Node>`. `ChildNodes` is a live view of the node's own list; `Children`, `GetElementsByTagName` and `GetElementsByClassName` return a list made when you ask, not a live collection.
- Observing changes is the `Document.Mutated` event, which raises a `MutationRecord` for every change as it happens (the standard's `MutationObserver` batches them in a microtask; a host that wants that does it on top).
- `Text` is also the name of the `PeachBrackets.Text` namespace of the engine, so code that is itself inside a `PeachBrackets.*` namespace writes `Dom.Text`.

## Shadow trees and templates

`Element.AttachShadow(new ShadowRootInit(ShadowRootMode.Open))` attaches a `ShadowRoot` to an element that can host one (the standard's list of names, or a valid custom element name). `Element.ShadowRoot` returns an open root and `null` for a closed one. A `template` element made by `Document.CreateElement` has a `Content` fragment; its children are not its own.

## Not here yet

The members that need the CSS engine (`QuerySelector`, `Matches`, `Closest`), serialization (`InnerHtml`, `OuterHtml`), ranges, slot assignment and `Document.Title` are not part of this surface yet.
