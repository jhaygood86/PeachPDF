# Cross-origin isolation policies, document.domain, and the rest of the frame lifecycle

**Load-bearing idea:** the policies are engine API first (`PeachBrackets.Security.CrossOriginPolicy`: `EmbedderOf`, `OpenerOf`, `IsCrossOriginIsolated`, `ResourceAllows`, `FrameAllowed`, `KeepsOpener`), applied at the two places the engine itself loads a cross-origin thing (`HtmlDocument.Frames.cs` after the framing check, and `ImageLoadHandler` after the response), and bound to the script runtime by `ScriptHostServices.EmbedderPolicy`/`OpenerPolicy`/`MayEmbed(..., credentialless)`. A page with no script host gets the same behavior.

**Traps found by running it:**
- `ImageLoadHandler.IsCrossOrigin` is false for a document loaded from text with only a `<base>` (no `DocumentAddress`), so gating the new check on it made every CORP test pass for the wrong reason; `ResourceAllows` itself returns true for the same origin, so the check uses the document base and no pre-filter.
- `same-origin-allow-popups` keeps popups that have no policy (`unsafe-none`); the first table said the opposite.
- A new `Proxy` window (`iframe.contentWindow`) broke `event.source === frame.contentWindow` until the message source of a frame of this page was routed through the same proxy.
- Python heredocs that write C# source turn `"\r\n"` into a real newline in the string; use the Edit tool for any escape sequence.
- `default-src 'none'` also blocks the inline `<style>` that declares the `@font-face`, so a `font-src` test needs `default-src 'unsafe-inline'`.

**Also landed:** `document.domain` (suffix rule, same-origin-domain in `ScriptOrigin.Same`, off under `Origin-Agent-Cluster: ?1` or isolation), `window.crossOriginIsolated`/`originAgentCluster`, `iframe.credentialless`; POST in frames (the body travels in `_framePosts` on the runtime that owns the frame, handed over through `TopRuntime._pendingPost` because the navigator callback only carries an address); `beforeunload`, `pagehide`/`unload` for removed iframes (`DiscardFrame`); `defaultView` of a frame document is the stable window; link `target=_blank` through `OpenAuxiliary` when the host listens; `history.state` as JSON on the entry; `font-src`/`media-src`/`object-src`/`worker-src` gates and `report-uri` delivery.

**Not done:** see [the navigation gap](../accepted-gaps/navigation-model-is-same-document-and-frame-location-only.md) and [the CSP gap](../accepted-gaps/csp-eval-error-type-and-report-delivery.md); public suffix list for "same site"; `Cross-Origin-Opener-Policy` application at `window.open`; CORP for fonts, scripts and media; CORS exemption for images.

**Evidence:** net10.0 Debug suites (Scripting, PeachBrackets, Engine) green; solution Rebuild 0 warnings.
