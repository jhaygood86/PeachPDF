# Baselines for the DOM / layout-tree / fragment-tree restructuring

The plan (parser -> public DOM -> layout tree -> fragment tree, no probe rebuilds) is delivered in phases; each phase must leave the output of non-script documents unchanged. What it is measured against:

- **Showcase output**: `tools/showcase-hashes.py` over the harness's PDFs (267 showcases). Two renders of one build hash identically once dates, ids, annotation names, font subset tags and the encrypted file's bytes are normalized, so a diff between builds is a real change. Render with `dotnet run --project src/harness/PeachPDF.TestHarness -f net10.0 -c Release -- <dir>`.
- **arstechnica.com scripted in the WinUI example** (`--web <result> https://arstechnica.com/ --scripting`, Debug, 2026-11-29): `loaded in` 24-26 s; the document was loaded again for layout reads **12 times, 18.5 s in all** (about 0.9 s clone + cascade, 0.5 s layout each); 17 timers still waiting past the 30 s virtual limit; one `TypeError ... 'endsWith'` of unknown origin. The log line "Layout reads loaded the document again N times, T ms in all" in `scripts.log` is the number to drive to 0.
- **Steady-state layout** of that page is about 0.3 s (the earlier 0.5 s includes JIT); `layout.pass` and `layout.finish` are now spans of the `PeachBrackets` activity source under `layout`.
- **Floors**: the files under `src/harness/PeachBrackets.WptRunner/wpt/` (`wpt-floors.json`, `wpt-floors-scripting.json`, `wpt-floors-dom.json`) are never lowered by any phase.

Traps found while building the gate: a font subset tag (`/AKSVAA+Arial`), the `/NM` annotation GUID and the `/M` modification date all change between two renders of the same build, and an encrypted file differs in every byte.
