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
