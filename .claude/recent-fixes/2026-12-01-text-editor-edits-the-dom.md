# The text editor edits the DOM with the boxes, so the DOM is never out of step with the box tree

**Design (the link first).** A text box now holds a `TextOrigin` (`Html/Core/Dom/TextOrigin.cs`, set on `CssBox.TextOrigin`): the DOM `Text` node it was made from, how many consecutive text
nodes it covers (`Count`, more than one only when a script put two side by side, since `LayoutTreeBuilder` joins adjacent runs into one box) and `Offset`, where in that data (the nodes
joined) the box's own text starts. A load shortens a box's text from the front in exactly two places (the leading collapsible white space of a run that continued from the box before,
`StripLeadingCollapsibleWhitespace`, and the first letter a `::first-letter` box took, `SplitFirstLetter`), and both add what they cut to `Offset`, so for every text box of a loaded page
`Text == data.Substring(Offset, Text.Length)`, and an edit of the box is the same edit of the node: `data.Replace(Offset + a, b - a, inserted)`. `LayoutTreeBuilder` records the origin when it
makes the box; for the boxes the parser of boxes makes (an XHTML page, the scripted page's fallback parse) `ElementBinder` now also makes the text nodes its mirror DOM lacked (a mirror whose
elements had no text said `:empty` of every element) and binds each text box to its node, in order, on every reload. The link is one reference per text box (not three fields) because text
boxes are most of a tree.

Steps are listed below as they land; each ends green on `PeachBrackets.Tests`, `PeachBrackets.Engine.Tests`, `PeachBrackets.Scripting.Tests` and `PeachPDF.Tests` (net10.0, Debug).

## Step 1: the link

- `TextOriginTests` (Engine.Tests) pins that every text box of a set of loaded pages (entities, white space runs, comments between text, `<pre>`, `::first-letter`, RTL, tables, lists, an XHTML
  page and its reload) maps to the node and offset its text came from.

## Step 2: character edits

- `Replace`/`InsertInto` change the node's data with the box's text (`CharacterData.ReplaceData` at `Offset + index`, so live ranges follow and a record is raised). A box emptied by
  the edit loses its node too, unless the node still holds the white space loading collapsed away. A box the DOM has no node for, inside a document that has a DOM, **refuses the edit**
  (`IsLinkedToDom`) rather than leaving the DOM saying something else; a document with no DOM (a declarative page) edits the boxes alone, as before.
- `RedoText` puts back the leading space loading removed, so it must also keep the offset true: it takes the space back from the node (`Offset--`, the character that was there) and only inserts one
  when the offset is 0. This is what keeps `Text == data[Offset..]` across the collapse that runs again afterwards (`StripLeadingCollapsibleWhitespace` adds it to the offset again).
- Several text nodes behind one box (a script's `createTextNode` next to another) are joined into the first the first time the box is edited (`NodeOf`), as `normalize()` would.

## Step 3: split and join

- `IsMirrored(block, needsElement)` says the boxes under a block are the nodes under its element (every box that stands for a node has it, the node's parent is the parent box's node, an anonymous wrapper holds
  its parent's children). A split or join of a block in a document with a DOM is **refused unless it holds**, because it moves the nodes the way it moves the boxes (`MoveNodesFrom`: the first node of the
  moved boxes and every node after it, so boxless white space and comments travel with their neighbours). An anonymous block cannot be split or joined in a DOM document (it has no element to copy).
- `CloneAfter` copies the element (`CloneNode(false)`, minus `id`) after the original, and gives the clone box its **own** `HtmlTag` with `Node` set and `Element.PrimaryBox` pointing back. The old
  `WithoutId` returned the original's `HtmlTag` when there was no id, which would now share one `Node` between two boxes. A text box is cut with `Text.SplitText` at `Offset + index`.
- `Join` moves the second paragraph's nodes into the first and removes its element. The two texts that touch are one node (`JoinText`). It only joins them when they are adjacent boxes: the old test
  (`last` is a child of the paragraph and `moved[0]` is plain text) also joined `a` in `<p>a<img></p><p>c</p>` with `c` across the image.
- `HtmlDocument.EditAsync` invalidates `ElementIndex` after the change: it cached boxes by element and would not know the new elements.

## Step 4: wrap and unwrap

- `Wrap` makes the element with `Document.CreateElement` before it changes anything (a name or attribute the DOM refuses is a refusal, not a half edit), puts it before the first covered node and moves the
  covered nodes (and whatever lies between them) into it. The covered boxes are still new boxes (not moved ones: see the comment in `Wrap`), each with the same node and offset.
- `Unwrap` puts the element's nodes in its place in the DOM, removes the element, and joins touching texts with `JoinText`.

## Step 5: BoxTreeEdited is gone

`HtmlContainerInt.BoxTreeEdited` (set by `RecascadeSubtree`, and the reason `ElementCascade.CanStyle` was false for an edited document for the rest of its life) is deleted, and `RecascadeSubtree` runs on
the element cascade like every other cascade. Every element box the editor makes has its element, so the nth-child tests of `TextEditTests` (`:nth-child` after a split or join) now run on the DOM's sibling positions.
`AfterEdits_EveryElementBoxIsStyledFromItsElement_AndTheNewOnesHaveAStyle` pins `CanStyle` for every element box after a split and a wrap.

## Left alone (and why)

- **No quiet DOM operations were needed, and no second update happens.** The editor uses the public DOM API (`ReplaceData`, `SplitText`, `InsertBefore`, `AppendChild`, `RemoveChild`). Those raise mutation
  records and `Document.LayoutChanged`, and the only subscriber is `ScriptHostServices` (the live script document's layout probe), which then makes its probe again on the next layout read; nothing
  applies the DOM change to the shown boxes a second time, because `HtmlDocument` does not listen to the DOM (it applies a script's changes at the end of the script phase, from `live.Version`, which an editor
  edit outside a phase does not look at). A later script phase sees an editor edit as part of the DOM it starts from.
- **`HtmlTag.SourceOrdinal` of the new boxes is still -1** (as before the change: new boxes got no ordinal), so the accessibility tree names them `n<k>`, not `e<ordinal>`. Renumbering the ordinals after a structural edit
  would shift every later element's ordinal, which `OrdinalAttributeOverrides` and the disclosure state still key by; that is a separate change.
- A document the edit refuses because its boxes do not mirror its nodes (a script took nodes out of the DOM the page shows) reports it as the usual refusal reason.
