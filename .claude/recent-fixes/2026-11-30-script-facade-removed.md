# The script facade is gone: the Jint binding works on the public DOM and the host services

**Landed on `feat/dom-tree` (nothing pushed).** `PeachBrackets.Scripting` had its own `ScriptNode` / `ScriptDocument` / `ScriptMutation` types
(`Internal/Facade`, about 1,300 lines) between the interpreter and `PeachBrackets.Dom`: one handle per DOM node (a `ConditionalWeakTable`), a
document wrapper that forwarded about 80 host-service members, and a record type that re-wrapped `MutationRecord`. They are deleted. The runtime keys
its wrappers by `PeachBrackets.Dom.Node` (reference identity), a mutation is the DOM's `MutationRecord`, and the services of a document come from the
document's own `StyleHost` (`ScriptRuntime.ServicesOf`, which makes them through `ScriptHostServices.ForDocument` for a document a script made).

## What is where now

- `Internal/ScriptRuntime.Documents.cs`: `DocumentOf(node)`, `ServicesOf(document|node)`, `CreateDocument`/`ParseDocument`/`FromParsed` (documents a script
  makes get services), `CreateFragment` (parse markup for a context into a holder).
- `Internal/NodeAccess.cs` (an extension block over `Node`): the operations a prototype shared by every node kind asks of a node typed as `Node`
  (`GetAttribute`, `Data`, `LocalName`, `QuerySelector`...), each one the public DOM member of the kind it names and nothing when the node is another kind.
  `Internal/ServiceAccess.cs`: the layout reads of `ScriptHostServices` taking a node. Neither is DOM behavior; neither has state.
- Element-only prototypes read their receiver through `En(self)` (an element or "Illegal invocation"), and `ChildNodes` is the DOM's live list: a loop that
  changes it iterates `.ToArray()` (the facade's `Children` was a snapshot; `replaceChildren`, `document.open/close` needed it).
- `ScriptHostServices.Window` makes the window of a document the first time the host asks (`Document.AttachWindow` is internal again).
  `Element.AttachedShadowRoot` is internal (a closed root is reachable by neither script nor a C# caller of the DOM) and `ScriptHostServices.NoteChanged` is internal.

## Behavior that follows the standard now (what the facade did differently)

- Attribute names are matched by the DOM: without regard to case for an HTML element of an HTML document, exactly otherwise. The facade matched ignoring
  case everywhere, so `svg.getAttribute('viewbox')` found `viewBox`; it no longer does (a browser does not either).
- Tree errors are the DOM's `DomException`s mapped by `Guard`/`Dom` to the page's `DOMException`; the facade's own `InvalidOperationException` checks are gone.
- A selector that does not parse is the DOM's `SyntaxError`; `QueryGuard` maps it.

## Traps found by running it

- `remove`/`before`/`after`/`replaceWith` and `previousElementSibling`/`nextElementSibling` are defined once on the element prototype and **copied** to the
  character data and document type prototypes (in Extras.cs), so they must read `Sn(self)`, not `En(self)`: the first
  version failed `t.before('B')` on a text node with "Illegal invocation".
- The text-to-element sed of `.Children` to `.ChildNodes` also hit `BoxReport.Children` and an event-interface tuple's `Parent`; the compiler found them.
  A rename that is not type-aware needs the build, not a read.
- A native member of the same name wins over an extension on a receiver typed `Element` (`Element.TagName` is the qualified upper-case name, the facade's
  `TagName` was the local name), so the extension surface does not reuse a DOM member's name with another meaning: the facade's `TagName` became `LocalName`.

## Not done

- `ScriptHostServices.Document`, `ForDocument` and `ElementsInOrder` stay public: the first two are how a host reaches the DOM it runs scripts in and the
  services of another document of the same page (an iframe, a `DOMParser` result), and `PeachBrackets.Tests` uses `ElementsInOrder` as the partner of `OrdinalOf`.
- The extension helpers could shrink further by typing more variables as `Element`; they are a convenience of the shared prototypes, not a layer.
- The WPT gates were not run here. The attribute-case change above is the one most likely to move a floor.

Verified (net10.0): `PeachBrackets.Scripting.Tests` 753, `PeachBrackets.Tests` 2134, `PeachBrackets.Engine.Tests` 20918; the WPT runner, `PeachPDF.Tests`,
the benchmarks and the WPT runner tests build without warnings.
