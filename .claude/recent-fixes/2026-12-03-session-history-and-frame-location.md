# Session history in the engine; location/history bound over it; frames follow location

**Idea:** `SessionHistory` (public, `PeachBrackets.Navigation`) lives on the container and is shared by `HtmlDocument.History` and `ScriptHostServices.History`; the Jint side (`ScriptRuntime.Navigation.cs`) is a JS script over a small native bridge, with state kept JS-side by entry key (a structured clone) so the engine type stays host-neutral. A frame's location setter sets `_frameNavigations[iframe]`, drops the cached frame and calls `Frame()` again: the load path is the one that ran the first time (policy checks, XFO, sandbox included).

**Traps:**
- Workers redefine `location` on their global: the window's must stay `configurable`.
- Events from `location.hash` are queued with `setTimeout(0)`, so a handler installed in the same script still sees the first one; tests that count events install handlers in a later timer.
- A frame with no address of its own (blank/srcdoc) keeps the old static `location` (its history would otherwise start at the embedder's address); a frame with an address uses the live one.
- The old window object of a navigated frame is not the new `contentWindow` (identity is not kept).

**Not done:** see the accepted gap on the navigation model.

## Links inside frames (target selection)

A click on a link in a frame used to raise `NavigationRequested` on the frame's own services, which nobody listens to, so it did nothing. `ScriptRuntime.ActivateLink` now applies the "choose a navigable" rules first: empty/`_self` is the frame itself, `_parent` the frame around it, `_top` the page, any other name the iframe of that `name` anywhere in the frame tree (`FindNamedFrame`). A frame is navigated through the same `_frameNavigator` that `location` uses (so XFO, CSP and sandbox still apply). The page itself and unknown names (`_blank`) still go to the host. A sandboxed frame without `allow-top-navigation` (or `-by-user-activation`, a click being an activation) cannot send a link to `_top` at all (`Sandboxing.AllowsTopNavigation`, public). Not done: forms and `meta refresh` of a frame, `window.open` into a named frame, cross-document history.

## Forms and meta refresh in frames

`Element.RequestSubmit`/`Submit`/`ConstructEntryList` and `Document.FormSubmitted` are public DOM (a submit button's activation behavior calls `RequestSubmit`: validation, cancelable `submit`, then the event). The script runtime's `SubmitForm` follows a GET form of a frame to its action with the entries as the query (`FormEncode` is the x-www-form-urlencoded serializer), in the frame its `target` names, through the same chooser as links; `allow-forms` is honored. A form of the top page is left to the host's own `CreateFormSubmission` (a script click would otherwise navigate twice). POST is not followed: the frame loader sends no body. `<meta http-equiv=refresh>` of a frame is scheduled on the virtual clock when the frame is made (`ScheduleMetaRefresh`; a zero delay to the same address is ignored so it cannot loop). Top-level refresh is the host's until top navigation moves into the engine.

## BrowsingContext tree

`PeachBrackets.Navigation.BrowsingContext` (public) is the one place target choice and the sandbox navigation rule live; the script runtime's own frame search was deleted. `ScriptRuntime.Frame()` makes a nested context per iframe element (kept across navigations in `_frameContexts`, its children dropped when the document is replaced) whose `Navigator` is that runtime's `_frameNavigator`, and hands it to the frame's services (`ScriptHostServices.BrowsingContext`). Behavior change: a sandboxed frame may now navigate only itself, its own frames, and the top page when allowed; before, `_parent` and named siblings were open to it (per the spec, a sandboxed document has the sandboxed-navigation flag). Only frames a script host made have contexts; the layout-only frame path does not build the tree. `Navigator` on the top context is for a host to set; the script host leaves it null so the page's own navigations still reach `NavigationRequested`.

## Top-level navigation in the engine

`HtmlDocument.NavigateAsync`/`GoAsync`/`ReloadAsync` (HtmlDocument.Navigation.cs) read the page with `ReadFrameHtmlAsync` (the frame loader's reader: headers and final address come with it), push/replace the shared `SessionHistory` **before** loading, and pass it to the new document through `HtmlDocumentOptions.InheritedHistory` (internal) so the page's scripts see the right `history.length` and `Traversed` subscriptions from their first line (adopting it after the load left the scripts on a fresh history). `CloneForNavigation` makes the new options: `DocumentAddress` = the reached address, response headers, frame depth 0. Traversal across documents calls `History.Go` first (so `Traversed` fires on the old document, harmless as it is being replaced) and undoes it with `Go(-delta)` when the page cannot be read. Gaps: `history.state` of a pushState entry is not restored on another document (the state map is per script runtime); the script's own top `location.href = ...` still goes to the host as `NavigationRequested`; no `pagehide`/`pageshow`/`unload`; no `Referer` for the navigation; no CSP/XFO check of the top page (it is the top).

## window.open, opener and close

`BrowsingContext.OpenAuxiliary`/`Close`/`Opener`/`Owner`/`AuxiliaryOpened` are the engine side (usable with no script host); `ScriptRuntime.Windows.cs` binds `window.open/opener/close/closed/name` to them. Traps: `HtmlDocumentOptions.BrowsingContext`/`InheritedHistory` are reset in `CloneForFrame` and `CloneWithoutScripts` (a probe or frame document that adopted the host's context would detach the real page's frames); `AdoptBrowsingContext` detaches the previous page's frames, so a navigated document does not keep stale children. The opener is found through `BrowsingContext.Owner` (the runtime registers itself), so it works only for pages made by this script host. Gap: the window `open` returns for a new context is a stand-in (closed/name/location/close), not the opened page's window, because the page is loaded later by the host; an `<a target=_blank>` click still goes to the host as `NavigationRequested` without opening a context.

## Script navigation reaches the engine

A script's `location` set/`assign`/`replace` on the top page calls `BrowsingContext.Navigate("_self", ...)` first; when the top context has a `Navigator` the engine handles it (`NavigationRequest` with `Replace` read from `BrowsingContext.Replacing`), else the old `ScriptNavigation` path stays. `HtmlDocument.NavigationRequested` installs that navigator **only while it has a subscriber** (custom add/remove accessors): installing it always swallowed the navigations that every existing host (WinUI, Avalonia, Android, Apple) reads from `ScriptInputResult.Navigations`. Link clicks to the page itself or a new window still go to the host as `ScriptNavigation` (their `target` and `rel` matter to the host); only links into frames are handled by the tree. `NavigateAsync` drops the old document's engine navigator before loading so the new document does not call into the old one's event. A listener cannot be attached before a document's load-time scripts run (the document does not exist yet): use `HtmlDocumentOptions.BrowsingContext` with a `Navigator` for that.

## Lazy iframes

`LoadFrameAsync` (layout path) records a far `loading=lazy` `src` frame as `FrameContent` with source `deferred` and key `lazy|<key>` (never equal to the real key, so the next layout re-evaluates it with no special case) instead of fetching it; `IsNearViewport` compares `CursorQueries.ContentRectOf` with `Viewport` plus 1250 CSS px. Only `MediaType.Screen` documents with a viewport height defer (a PDF has no scroll; deferring would drop content). `LoadDeferredFramesAsync` re-runs `LoadFramesAsync` and reports the frames that got a document. Not done, deliberately: with a script host every iframe is made eagerly by the script runtime (`Frame()` from `contentWindow` and the insertion loops), so lazy has no effect there; deferring them would need the layout path to ask the runtime to build the frame (with its scripts) when it comes near, and a not-yet-loaded `contentWindow` that is the initial about:blank. `load` of a deferred frame fires only once it loads. Only the first page of a screen document is considered (a screen document is one tall page).

## Iframe load after navigation

`ScriptRuntime.ReloadFrame` (used by the frame navigator and by `HandleFrameAttributeMutation` for a changed `src`/`srcdoc` of a loaded iframe) rebuilds the frame's document and queues a `load` on the element with a zero-delay timer, but only once the element is in `_framesLoaded`: a navigation before the first `load` is that load (the initial load ran after the page script that navigated, so it reports the new address). Not done: a stable `contentWindow` across navigations (each navigation makes a new window object; a page holding the old one sees a stale window), `pageshow`/`pagehide`/`unload` on the old document, and attribute changes of an iframe in another script runtime's document.

## Stable contentWindow

`iframe.contentWindow` is one JS `Proxy` per element (`_windowProxies`, `WindowProxyOf`) that forwards every trap to the window the frame currently has (the same-origin window, or the cross-origin stand-in, chosen at each access), so a navigation changes what is behind it and `w === f.contentWindow` stays true. A message's `event.source` from a frame of this page is the same proxy. Not done: `document.defaultView`, `window.frames[i]` and the frame's own `window`/`self` still give the raw window, and a function read off the proxy is a fresh bound copy on each read.

## pagehide, unload and pageshow

A document's window gets `pageshow` (`persisted` false) right after its `load`. When an iframe's document is replaced (`ReloadFrame`), the frame runtime that showed it gets `UnloadDocument`: `pagehide`, then `unload`, and the runtime is dropped from `_frameRuntimes` so its timers and messages are no longer played. Not done: the same for the top-level document when a host navigates it (the host disposes the old document; no event runs), a `beforeunload` prompt, `persisted: true` (there is no back/forward cache), and `pagehide` when a frame element is removed from the page.

## Top-level unload

`IScriptHost.DocumentUnloading` (default no-op; `JintScriptHost` runs `ScriptRuntime.UnloadPage`: the frames' `pagehide`/`unload`, then the page's own) is called by `HtmlDocument.LoadPageAsync` after the next page was read successfully and before it is loaded, for a kept-alive document (`KeepAliveForInput`). A page that failed to read is not left, so it gets no events. A document that is only disposed gets none (`DocumentClosed` still means release). Not done: `beforeunload`, `pagehide` for a removed iframe element.
