# A script's layout reads are answered from a second copy of the document

While the scripts first run, a layout read is answered from a separate `HtmlDocument` built from the live DOM (`ScriptDocument.Probe`), and the page's own document is built from the same DOM again when they end. The plan for the DOM restructure listed removing that copy; it was **built and measured, and does not pay**, so the copy stays.

## What was tried

The page's own document served the reads for the initial script run: its tree was built from the live DOM (`ReloadAsync` over the adopted DOM, with transitions suppressed and text runs recorded), kept up to date in place by the existing update code, and the load that follows the scripts was skipped when that tree was current (`SetHtml` found `HostTreeReady`). After the run a separate copy took over, so a displayed document was never changed behind its view. A copy stayed in use when a media provider and a `video`/`audio` were present, or an HTML-in-canvas `canvas[content=drawable]` was (the copy lays that out differently). All 722 script tests passed with it.

## Why it was not kept

arstechnica (Release build, 6 interleaved runs each on an idle machine): load **12.2-13.4 s (median 12.4) with it, 11.7-13.9 s (median 11.9) without**. No gain, a little slower. The final rebuild it removes is cheap because everything is warm by then (fonts, style sheets, JIT) and costs about what the host path adds back (a reload restores the document's interaction state, which a fresh copy never had and had to be cleared; text runs are recorded during the run).

## What the attempt found, which is still true

- `ScriptDocument.HostProbeSuitable`-style checks that scan the DOM must not run on every read: a first version scanned the DOM three times per read and added 3-4 s to a script that makes thousands of reads. Per-version caching fixed it. Any check added to `CurrentProbe` is on the path of every layout read.
- The engine's allocation made while answering a read must be counted in `EngineWorkBytes`, or the script's memory limit counts it as the script's: the deferred layout (a layout that waits for the first read that needs geometry) was not counted, and a run now and then hit "Script has allocated ... but is limited to 268435456".
- A document that is rebuilt over and over keeps the focus, hover and pressed state of the one before; a fresh copy starts clean. Anything that reuses a document as a probe has to reset that state before each rebuild or a blur is not seen.

The patch is not kept; the approach is described here so that it is not tried again for the speed it was expected to give.
