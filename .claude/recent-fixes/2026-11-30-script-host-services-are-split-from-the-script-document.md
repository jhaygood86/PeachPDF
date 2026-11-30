# The host services are their own object

`ScriptHostServices` (public, `ScriptDocument.Services`) now owns what a script host needs besides the tree: the layout reads (`GetLayoutBox`, `GetBoundingBoxes`, `RenderElement`, `GetTextRects`,
`GetCaretAt`, `GetComputedValue`), the style checks (it is the document's `IDocumentStyleHost`), the probe/phase machinery, fonts, images, canvases, media, colors, the network, the page requests (scroll,
navigation), ordinals and placeholder sizes. All of it is typed with the DOM's `Element`; `ScriptDocument` keeps the facade (tree, factories, queries, mutation events) and one forwarding member for each
moved one, which wrap and unwrap `ScriptNode`. The move was done by slicing `ScriptDocument.cs` by anchors and retyping, so the code is the old code: nothing about when a probe is made or refused changed.

Why it matters: the Jint package can switch from `ScriptDocument` members to `Services` plus the DOM's own types, and then `ScriptNode`, `ScriptDocument` and the forwarders can be deleted.
Traps: `IDocumentStyleHost.GetComputedValue` is the explicit interface member (it adds the element's own `style` attribute as the answer when there is no layout) while the public `GetComputedValue` does not;
the ordinal walk (`DescendantsInShadowIncludingOrder`) is over DOM elements and must stay the engine's numbering (an element, its shadow tree, then its light children).
