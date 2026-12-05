# Isolation policies, frame POSTs and link windows

- A document whose response sets `Cross-Origin-Embedder-Policy: require-corp` (or `credentialless`) no longer shows a frame of another origin that has no `Cross-Origin-Resource-Policy` and no embedder policy of its own (unless the iframe is `credentialless`), and no longer shows a picture of another origin whose `Cross-Origin-Resource-Policy` excludes it. Before, those headers were ignored. Only a host that passes response headers (`HtmlDocumentOptions.ResponseHeaders`) is affected.
- A form posted inside an iframe (script host) now sends a `POST` request with its body; before it did nothing.
- With an `AuxiliaryOpened` handler on the top-level context, a click on a link with `target=_blank` (or a new name) opens an auxiliary context itself instead of reaching the host as a `ScriptNavigation`.
- `document.domain` can be set (it ignored the assignment); `window.crossOriginIsolated` and `originAgentCluster` exist.
- `font-src`, `media-src`, `object-src` and `worker-src` now refuse what a policy forbids, and `report-uri` receives a report of each violation.
- A navigated-away or removed page and frame get `pagehide` and `unload`; an iframe gets a `load` for each document it loads.
