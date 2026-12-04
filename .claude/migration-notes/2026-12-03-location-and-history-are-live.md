# `location` and `history` work, and a script can send a frame elsewhere

**Before:** `history.pushState`, `back` and the rest did nothing, `history.length` was 1, `location` was a snapshot, and setting the `location` of an iframe's window only validated the address.

**Now:** the page's `history` keeps entries (`HtmlDocument.History`), fires `popstate` and `hashchange`, and `location` follows it; assigning an iframe window's `location` loads that address in the frame. A page that used these to route inside a single document now sees its own state changes, and an ad frame that redirects itself by `location` is followed.

**Why:** the standard model, and sites that depend on it (single-page routing, frame busting, ad frames).
