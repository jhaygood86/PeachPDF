# Iframes show their page

Before: an `<iframe>` painted only its box (background and border); its `src`/`srcdoc` were never loaded, and a script's `contentWindow` ran none of the frame's own scripts.

Now: the page `src` (http, https, file, `data:`) or `srcdoc` names is loaded, laid out at the frame's content-box size and painted as vector content (PDF and SVG output stay vector). A document that embeds frames therefore renders more than it did, and a frame with a `src` fetches it when network access is allowed. Frames nest to a depth of 6; a frame naming an ancestor stays empty. With scripting on, frame scripts run in their own engine with origin checks (`SecurityError`), `sandbox` is honored, and cookies and Web Storage follow the origin. `CookieJar` is new public API; `HttpClientNetworkLoader` now sends and stores cookies when given one.
