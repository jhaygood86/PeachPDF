# Documents enforce their Content Security Policy for resources, scripts and forms

**Before:** only `frame-src`, `frame-ancestors`, `sandbox` and a style subset of a page's Content Security Policy were read; `script-src`, `img-src`, `connect-src`, `form-action`, `base-uri` and the rest had no effect, `eval` always worked, the `Referer` of a request ignored `Referrer-Policy`, and a frame's `allow` attribute was ignored.

**Now:** a policy in a `meta` element or in `HtmlDocumentOptions.ResponseHeaders` refuses the requests and scripts it does not allow (a `Report-Only` one only reports), `eval` is a `TypeError` where `'unsafe-eval'` is absent, `<base>` and form targets are checked, `securitypolicyviolation` is fired, the referrer policy shapes `Referer`, and `Permissions-Policy` with `allow=` gates the features a frame may use. A page that sent a policy it never obeyed will see resources and scripts it names blocked.

**Why:** these are the controls a site sets to keep content from loading or running where it should not; honoring only the framing half left the rest silently open.
