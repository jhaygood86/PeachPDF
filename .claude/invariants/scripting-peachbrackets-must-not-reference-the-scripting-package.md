# PeachBrackets and PeachPDF must not reference PeachBrackets.Scripting (or Jint)

Scripting is opt-in. The seam (`IScriptHost`, `ScriptHostServices`, the public `PeachBrackets.Dom`, `HtmlDocumentOptions.ScriptHost`, `PdfGenerateConfig.ScriptHost`) lives in
`PeachBrackets`; the interpreter lives in `PeachBrackets.Scripting`, which binds the public DOM and the host services and nothing else: it has no
`InternalsVisibleTo` grant (a test pins the set), so a DOM behavior the script binding needs is added to `PeachBrackets.Dom` as the standard's own member, where a C# caller
can use it too. There is no handle or facade type between the two (the `ScriptNode`/`ScriptDocument` wrappers were removed); a script wrapper is keyed by the DOM node itself. Only the `PeachPDF.Cli`, the WPT runner and tests reference the latter. A reference
from `PeachBrackets.csproj` or `PeachPDF.csproj` would make every consumer carry Jint and would blur "off by default".

## Traps

- The tree the script changed is **written back as HTML and parsed again** (`HtmlContainerInt.RunScriptsAsync`), only when `ScriptHostServices.Version > 0`.
  Measured: serializing every scripted page, even unchanged ones, dropped css-transforms from 542 to 300 passing WPT tests (SVG/foreign content does not
  round-trip). Keep the "unchanged keeps its source" rule, and a change to the tree made through any public DOM member reaches the document's version on its own.
- `SetHtml` re-runs for container-query passes and restyles with the *scripted* source (`_scriptedSource`); do not run the host again for it.
- The `(scripting)` media feature must keep `.Option()` in its converter so the boolean form `@media (scripting)` parses; without it the UA rule hiding
  `<noscript>` never matched even when scripting was on.
- Jint's `ClrFunction` cannot be called with `new`: constructors are made by `Js.Constructor` as script functions wrapping a native one.
