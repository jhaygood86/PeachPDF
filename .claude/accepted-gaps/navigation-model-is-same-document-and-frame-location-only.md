# Navigation: what the browsing-context model does not do

**What:** the engine owns the `BrowsingContext` tree, the navigate algorithm for frames and popups, the session history (with state, across documents) and auxiliary-window requests. A window a page opens with `window.open`, when no host shows windows (no `AuxiliaryOpened` handler), is a document of the engine with a script engine of its own that the opener's engine drives on its virtual clock (`ScriptRuntime.Popups.cs`); `Cross-Origin-Opener-Policy` is applied to it when it loads and on each navigation, and `noopener` returns `null`. Not done:
- A window a **host** shows (an `AuxiliaryOpened` handler, which the WinUI view raises as `WindowRequested`) is loaded by the host, so the opener holds a stand-in (name, address, `closed`, `close()`), not a window it can script. The Avalonia, Android and Apple views do not run scripts, so they have no page that opens windows and raise nothing.
- A popup is not painted and is not moved, resized or focused (`moveTo`, `resizeTo`, `focus` are no-ops); its document is laid out only for the layout reads its own scripts make.
- `window.frames[i]`, a frame's own `window`/`self` and a function read off `contentWindow` are not the same object as the stable `contentWindow` (the proxy is `iframe.contentWindow`, `defaultView`, the `event.source` of a message, and what `window.open` returns).
- Any POST of the page itself is the host's; `window.history` state is kept as JSON (no structured clone of Maps, Dates or typed arrays across documents).
- No prompt from `beforeunload` is shown.
- Cross-origin `window.name` clearing on navigation to another origin.
- COOP is applied to the opener-versus-opened relation only: `Cross-Origin-Opener-Policy-Report-Only`, `same-origin-plus-COEP` and the group switch of a navigation inside a frame are not.

**Why left:** each needs the host to own windows or a response the engine cannot see before loading; the engine side is in place for a host to use.

**Revisit when:** a view library wants multi-window browsing, or Apple's views can be built and run.

**Isolation limits:**
- `Cross-Origin-Resource-Policy` and the embedder policy are enforced for frames, images, style sheets, scripts and SVG images; fonts, media (`<video>`/`<audio>` through the media seam), workers and `<object>` are not checked, yet `crossOriginIsolated` reports true. A CORS image (`crossorigin` plus `Access-Control-Allow-Origin`) is wrongly refused under `require-corp`.
- "Same site" and the `document.domain` suffix rule use `PublicSuffix`, whose built-in rules are the country-code second levels and hosting domains pages most often sit under, not the whole public suffix list: a host that needs it passes the list to `PublicSuffix.Add`.
- A multipart POST in a frame carries the entries' text only (no files); a frame POST carries no `Origin` header, and the redirect after it is followed as a GET only if the network layer does so.
- Reports (`report-uri`, `report-to`) are sent synchronously when the violation is raised, without retry or batching, and without trimming the URIs to origin and path.
- The back/forward cache is not implemented: a traversal loads the entry's document again, so `pageshow`/`pagehide` always have `persisted: false`. The standard lets a user agent do that (the cache is an optimization it may skip), so this is a choice and not a deviation.
