# Navigation: what the browsing-context model does not do

**What:** the engine owns the `BrowsingContext` tree, the navigate algorithm for frames, the session history (with state, across documents) and auxiliary-window requests. Not done:
- `window.open` hands the script a stand-in (name, address, `closed`, `close()`), not a window it can script: a host that shows the window loads a document with the context as `HtmlDocumentOptions.BrowsingContext`, and that document's scripts then see their `opener`, but the opener does not get the new window's real object.
- `Cross-Origin-Opener-Policy` is not applied when a window opens (the response is not known until the host has loaded it); `CrossOriginPolicy.KeepsOpener` is for the host to call.
- `window.frames[i]`, a frame's own `window`/`self` and a function read off `contentWindow` are not the same object as the stable `contentWindow` (the proxy is `iframe.contentWindow` and `defaultView`, and the `event.source` of a message).
- A `multipart/form-data` POST and any POST of the page itself are the host's; `window.history` state is kept as JSON (no structured clone of Maps, Dates or typed arrays across documents).
- No back/forward cache: `pageshow`/`pagehide` always have `persisted: false`, and a prompt from `beforeunload` is not shown.
- Cross-origin `window.name` clearing and browsing context group switching.
- The view libraries (WinUI, Avalonia, Android, Apple) do not open a window for `AuxiliaryOpened`; a host wires it.

**Why left:** each needs the host to own windows or a response the engine cannot see before loading; the engine side is in place for a host to use.

**Revisit when:** a view library wants multi-window browsing, or a host supplies a way to run documents of another window in the opener's engine.

**Isolation limits** (from the review of the isolation change):
- `Cross-Origin-Resource-Policy` and the embedder policy are enforced for frames and images only; style sheets, fonts, media, scripts, workers and `<object>` are not checked, yet `crossOriginIsolated` reports true. A CORS image (`crossorigin` plus `Access-Control-Allow-Origin`) is wrongly refused under `require-corp`.
- "Same site" and the `document.domain` suffix rule use the last two host labels (no public suffix list): `a.github.io` and `b.github.io` count as one site, and `co.uk` is accepted as a domain.
- A `report-uri` report is sent synchronously when the violation is raised, without `report-to` precedence and without trimming the URIs to origin and path.
- A multipart POST in a frame is dropped silently; a frame POST carries no `Origin` header, and the redirect after it is followed as a GET only if the network layer does so.
- A `target=_blank` link opens a window through `OpenAuxiliary` without telling the host's navigation handlers (the sandbox `allow-popups` rule is enforced by `OpenAuxiliary`).
