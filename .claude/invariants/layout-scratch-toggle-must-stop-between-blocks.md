# A scratch layout must end between blocks, and restore exactly

`HtmlDocument.BeginScratchToggleAsync` lays out only as far as the last changed block reaches. The pages it then paints are read as if the document were loaded in that state, so:

- The stop pass's break token must have no child token below the sibling level (`BeginsAfter(token, changed, betweenBlocks: true)`). A box open across the stop is not finished, and its borders/background paint from a partial height. Symptom: borders and side rules of the next sibling missing on the last page, text identical.
- Everything the emitter, named pages, blank slots and frozen slots held for the tail must be put back by `RestoreScratchLayoutAsync`; `ScratchMatrixTests` (pixels against a fresh load, round trip equality) and `DetailsToggleOracleTests` are the oracle.
- Never add a path that skips the restore: there is no copy of the document to fall back on.
