# window.scrollTo is a request to the host

`mathml/relations/css-styling/out-of-flow/fixed-positioned-001` scrolls the page with `window.scrollTo(50, 100)` and expects the fixed boxes to stay put while the rest moves.
`scrollTo`, `scrollBy` and `scroll` were no-ops, and `scrollX`/`scrollY` were constants.

The document does not scroll the page - "the host scrolls the surface itself" (`HtmlDocument.IsScrollContainer`) - so the script's call can only be told to the host:
`ScriptDocument.RequestScroll` keeps it on the container (`ScriptScroll`, CSS px) and `HtmlDocument.RequestedScroll` hands it over in points. The WPT runner reports it with
`SetViewport(new Rect(x, y, ...))` and paints under a translation of `-x, -y` CSS px; with that the fixed boxes sit where a browser puts them. Only scrolls made while the scripts
run (before layout) are reported; one made later, from an event or a timer after load, is not.

Both new members are in `PublicApi.txt` (the only difference in the snapshot). Evidence: MathML scripting reftests 274; `WindowScrollTests`.
