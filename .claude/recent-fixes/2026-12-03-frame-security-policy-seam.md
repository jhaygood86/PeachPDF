# Frame security policy: one parser for sandbox and CSP framing directives

- `PeachBrackets.Security` (public): `SandboxingFlags`/`Sandboxing.Parse` and `ContentSecurityPolicyList` (`AllowsFrameAncestors`, `AllowsFrameSource`, `Sandbox`, `HasFrameAncestors`). `FrameEmbedding` (X-Frame-Options + frame-ancestors) now calls it; the three ad-hoc `sandbox` parses (script `Frame()`, `StartFrameRuntime`, layout) are gone.
- Embedder policy = meta elements (raw text kept on the internal style-only `ContentSecurityPolicy.RawPolicies`) + `HtmlDocumentOptions.ResponseHeaders`; `CloneForFrame` gives a frame the headers of its own response. The script path has only the meta part (`ScriptHostServices.MayFrame`) until top-level headers are plumbed through `ScriptHostServices`.
- Trap: a cross-origin frame has `contentDocument === null` whether or not the policy blocked it, so a script test of `frame-src` must frame a same-origin address and check the request log, not the document.
- Trap: meta-delivered `frame-ancestors`/`sandbox`/`report-uri` are ignored by the standard; `Parse` drops them for meta so a page cannot protect itself from framing with a `meta`.
- Not done: `Referrer`, subresource gating, `script-src`, violation events (phase 3); report-only policies are parsed but never reported.
- Evidence: `SecurityPolicyTests` (truth tables), `IframePaintTests` (meta/header frame-src), `FramePaintTests` (sandbox directive, meta frame-src through scripts); WPT `x-frame-options` 143/157 subtests.
