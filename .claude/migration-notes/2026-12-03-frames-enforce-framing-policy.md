# Frames enforce X-Frame-Options, frame-ancestors, frame-src and CSP sandbox

**Before:** an `<iframe>` showed whatever its `src` named. The response headers were not read, so `X-Frame-Options: DENY` and `Content-Security-Policy: frame-ancestors 'none'` had no effect, a page's own `frame-src` did not stop a request, and the `sandbox` directive of a response was ignored.

**Now:** a response that forbids being framed by the documents around it is not shown (the frame is blank, still fires `load`, and its window is of no origin). A page whose policy (a `meta` element, or `HtmlDocumentOptions.ResponseHeaders`) does not allow a frame's address never requests it. The `sandbox` attribute and the response's `sandbox` directive add up. A document a host laid out with frames that relied on the old behavior to embed a protected page will now see a blank frame.

**Why:** these headers are how a site says who may embed it; showing the page anyway is the clickjacking hole they exist to close.
