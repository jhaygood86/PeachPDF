# Tagged PDF structure tree follows the source order (#2543)

**Symptom:** with `EnableTaggedPdf`, `/Document`'s kids were `L, Table, H1, P, H2, P, ...` for source `H1 P H2 P UL H2 P Table`, and a table's `/Caption` came after `/THead`/`/TBody`.

**Cause:** `PdfTagRecorder` appends an element to its parent the first time its key is opened, so tree order was first-paint order. Grouping elements (L, Table, THead) open when their block box is painted, content elements (H1, P, Caption) only when their inline content is painted, which the stacking phases do later.

**Fix:** `PdfTagRecorder.KeyOrder` (set by `StructureTagBuilder` from `StructureNode.DocumentOrder`) records a document order for each element when it is created; `Finish` stably re-sorts the child-element slots of each parent by it (marked content stays put, unknown order inherits the previous sibling's). Not done at paint time because paint order itself is correct for pixels.

**Traps:**
- `HtmlContainerInt.DocumentOrderOf` numbers a depth-first walk of `Root`. A table's `<thead>`/`<tfoot>` are *detached* from `Boxes` and stood in for by `CssProxyBox`es, so they are not found in a plain walk: the walk puts each proxy's `SourceBox` back at `SourceIndex`. Without that the header sorted before the caption (unknown order = 0).
- A list item's `LBody` shares its item's key; it gets no order of its own so it stays after `Lbl`.
- Evidence: `TaggedPdfStructureTreeTests.StructureTree_FollowsSourceOrder_ForListsAndTables` (with and without PDF/A-3b).
