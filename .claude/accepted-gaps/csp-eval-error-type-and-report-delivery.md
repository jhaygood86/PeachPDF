# CSP: `eval` refusal is a TypeError, and `report-to` is not delivered

**What:** with a policy that forbids `'unsafe-eval'`, `eval`/`new Function` throw `TypeError` (Jint's string-compilation switch), where the standard has them throw `EvalError`. A violation is posted to the addresses of `report-uri` (as an `application/csp-report` JSON body, by the script network), but `report-to` (the Reporting API) is parsed and not delivered; it reaches `securitypolicyviolation` listeners and `ContentSecurityPolicyList.Violated` as well.

**Why left:** the engine's switch has no error-type hook, and `report-to` needs the Reporting API (endpoint groups, retry, batching), which is outside the engine. Tests that only check that eval is refused pass.

**Revisit when:** Jint exposes the error type, or a host needs `report-to` delivery (it can send from `Violated`).
