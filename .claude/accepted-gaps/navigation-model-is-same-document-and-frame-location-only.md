# Navigation: only same-document history and frame location are done

**What:** `history`/`location` fragments and `pushState` work over the engine's `SessionHistory`, and a frame follows its window's `location`. Not done: cross-document session history (traversing back into an earlier loaded document), a joint history across frames, top-level navigation inside the engine (the host loads what `NavigationRequested` reports), link/form/`meta refresh` navigation of frames, `window.open` with real windows, `unload`/`pagehide`/`pageshow`, `load` re-firing on a navigated iframe, a stable `contentWindow` identity across a frame's navigations, and lazy loading.

**Why left:** these need a browsing-context tree that owns documents and entries; this change keeps the entries and the frame reload as the foundation. Tracked by the plan's phase 4 remainder.

**Revisit when:** the `BrowsingContext` type exists; each item above is then a trigger into one navigate algorithm.
