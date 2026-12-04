# CSP execution, referrer policy and permissions policy

**Idea:** one `ContentSecurityPolicyList` per document (header + meta, built by `HtmlContainerInt.GetContentSecurityPolicy`, cached while the meta policies are unchanged) answers every question: `MayLoad(directive, uri)` for resources (image, stylesheet loaders, frames), `IScriptExecutor.MayRun` for scripts, `AllowsBaseUri` in `DocumentBaseUri`, `AllowsFormAction` in `BuildSubmission`. `PolicySelf` is what `'self'` means (a document loaded from text has no address, so its base, else `about:blank`).

**Traps:**
- The cascade fallbacks are per directive (`script-src-elem` -> `script-src` -> `default-src`; `frame-ancestors`/`form-action`/`base-uri`/`sandbox` never fall back). A test that passes only `default-src 'none'` must still allow `form-action`.
- `PermissionsPolicy` delegation: a frame is allowed a feature only if the embedder allows it AND, when the embedder declares an allowlist, the frame's origin matches it; the default allowlist is `'self'`, so a cross-origin frame needs `allow=`.
- Jint's `StringCompilationAllowed=false` throws a `TypeError`, where the standard has `EvalError`. Accepted: see the accepted gap.
- A scripted multi-line replacement of CRLF files with Python silently matched nothing; use the Edit tool.

**Not done:** report delivery (`report-uri`/`report-to`), `font-src`/`media-src`/`worker-src` gates beyond what loads through the shared handlers, CSP on inline styles from a header (only `meta`).
