# CSP: `eval` refusal is a TypeError, and violations are not delivered to report-uri

**What:** with a policy that forbids `'unsafe-eval'`, `eval`/`new Function` throw `TypeError` (Jint's string-compilation switch), where the standard has them throw `EvalError`. `report-uri`/`report-to` are parsed but nothing is sent; a violation reaches `securitypolicyviolation` listeners and `ContentSecurityPolicyList.Violated` only.

**Why left:** the engine's switch has no error-type hook, and a report needs the Reporting API, which is outside the engine. Tests that only check that eval is refused pass.

**Revisit when:** Jint exposes the error type, or a host needs delivery (it can send from `Violated`).
