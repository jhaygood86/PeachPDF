# The parse is a pure function of the source

`HtmlParser.ParseDocument` must build the same tree from the same source every time. An element is named by its `Element`; the one place two parses of the
same source are still matched is `ElementPairing.Pair` (a scripted or XML page's disclosure twin), which walks both documents together.

Why: a host-driven change (form value, `:hover`/`:focus` state, text-area scroll, chosen files, attribute overrides) is applied to the element it was made
on, and where a second parse stands in for the first the pairing by place has to mean the same element in both. Anything the tree construction does that depends on
more than the source (time, a counter that survives the parse, iteration order of a hash set) makes the second parse number differently and the change
land on the wrong element. The adoption agency and reconstruction create and move elements; they are safe because the pairing walks the finished tree.

Symptom to recognise: a form field's edit, focus ring or validation message appears on the neighbouring control after a restyle, only on documents
with misnested markup.
