# CSP execution, referrer policy and permissions policy

**Idea:** one `ContentSecurityPolicyList` per document (header + meta, built by `HtmlContainerInt.GetContentSecurityPolicy`, cached while the meta policies are unchanged) answers every question: `MayLoad(directive, uri)` for resources (image, stylesheet loaders, frames), `IScriptExecutor.MayRun` for scripts, `AllowsBaseUri` in `DocumentBaseUri`, `AllowsFormAction` in `BuildSubmission`. `PolicySelf` is what `'self'` means (a document loaded from text has no address, so its base, else `about:blank`).

**Traps:**
- The cascade fallbacks are per directive (`script-src-elem` -> `script-src` -> `default-src`; `frame-ancestors`/`form-action`/`base-uri`/`sandbox` never fall back). A test that passes only `default-src 'none'` must still allow `form-action`.
- `PermissionsPolicy` delegation: a frame is allowed a feature only if the embedder allows it AND, when the embedder declares an allowlist, the frame's origin matches it; the default allowlist is `'self'`, so a cross-origin frame needs `allow=`.
- Jint's `StringCompilationAllowed=false` throws a `TypeError`, where the standard has `EvalError`. Accepted: see the accepted gap.
- A scripted multi-line replacement of CRLF files with Python silently matched nothing; use the Edit tool.

**Not done:** report delivery (`report-uri`/`report-to`), `font-src`/`media-src`/`worker-src` gates beyond what loads through the shared handlers, CSP on inline styles from a header (only `meta`).

## Remaining fetch directives and report-uri

`font-src` gates `@font-face` url() sources (`CascadeApplyStyleFonts(mayLoad:)`, the next source is tried), `media-src` gates a video's `src` and `<source>` choices (`CssBoxVideo.Allowed`), `object-src` an `<object data>` (before the image handler, which still applies `img-src` to what it loads), `worker-src` (then `child-src`, `script-src`, `default-src`) a worker script (`ScriptHostServices.MayLoad`, public). `report-uri` is delivered: each violation is POSTed as `application/csp-report` JSON to the addresses of the violated policy, synchronously, failures swallowed. Not done: `report-to`, `<embed>`/`<applet>` (no loader of their own here), `manifest-src`.
