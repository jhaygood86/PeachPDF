# Popups as engine documents, COOP at window.open, report-to, multipart, wider CORP, public suffixes

Closes most of the gaps left by the navigation-model and isolation commits (see the rewritten accepted-gap files).

- **A popup is a document with an engine** (`ScriptRuntime.Popups.cs`). `window.open` with no `AuxiliaryOpened` handler fetches the address, applies the response's sandbox and `Cross-Origin-Opener-Policy`, parses it and starts a `ScriptRuntime` over it that the *opener's* runtime pumps in its `_frameRuntimes` (so timers and messages stay on the one virtual clock). The opener holds a JS `Proxy` (`PopupProxyOf`) whose target is looked up on each access, so a popup that navigates keeps the object the opener was given. A handler (WinUI's `WindowRequested`; the Avalonia, Android and Apple views run no scripts, so they have none) turns this off: the host owns that window's document, and running the scripts twice would be wrong. Trap: `noopener` returns **null** from `window.open` (the standard), which the old stand-in did not.
- **COOP.** `KeepsOpener` is evaluated when the popup's response is known, at the first load and on every popup navigation; a mismatch calls `BrowsingContext.SeverOpener()` (opener gone, name cleared, `OpenerSevered`), and the opener's proxy then answers a closed window.
- **Per-document response headers.** `ScriptHostServices.ResponseHeaders` overrides the page's headers for a popup's document (before this a frame or popup read the *page's* `Cross-Origin-*` headers).
- **report-to.** `Reporting-Endpoints` (`group="url"`) first, the older `Report-To` JSON second; a `csp-violation` report as `application/reports+json`.
- **multipart/form-data** frame POSTs carry the entries' text.
- **CORP/COEP** is now checked by `HtmlContainerInt.ResourceAllowed` for style sheets, scripts and SVG images as well as pictures and frames. Fonts and media are not.
- **`PublicSuffix`** replaces the last-two-labels guess for "same site" and `document.domain`. The bundled rules are a curated set (country-code second levels, common hosting domains); `PublicSuffix.Add` takes the full list. `RegistrableDomain("localhost")` is `localhost`.
- **Back/forward cache is deliberately not built**: the standard lets a user agent skip it, so `persisted: false` is conformant.

Evidence: `PopupWindowTests` (8), `PublicSuffixTests`, `ResourcePolicyTests` (stylesheet CORP), `ContentSecurityPolicyTests` (multipart, report-to x2); Scripting 939, PeachBrackets 2893-class suites green on net10.0 Debug.
