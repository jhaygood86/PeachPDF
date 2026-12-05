# CSP: `eval` refusal is a TypeError

**What:** with a policy that forbids `'unsafe-eval'`, `eval`/`new Function` throw `TypeError` (Jint's string-compilation switch), where the standard has them throw `EvalError`. A violation is posted to the addresses of `report-uri` (an `application/csp-report` JSON body) and to the endpoint `report-to` names in `Reporting-Endpoints` or the older `Report-To` header (a Reporting API `csp-violation` report, `application/reports+json`), through the script network, and reaches `securitypolicyviolation` listeners and `ContentSecurityPolicyList.Violated` as well. Reports are sent at once, with no retry, batching or `age`.

**Why left:** the engine's switch has no error-type hook. Tests that only check that eval is refused pass.

**Revisit when:** Jint exposes the error type.
