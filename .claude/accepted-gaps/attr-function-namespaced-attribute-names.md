# `attr()` does not read namespaced attribute names

`attr(ns|name type(<color>))`, `attr(*|name)` and `attr(|name)` (CSS Values 5 `<attr-name>`) are not resolved: the whole name, `|` included, is looked up as a plain attribute, so the declaration takes its fallback. WPT `css/css-values/attr-namespace-valid.xhtml` and `attr-namespace-case-sensitivity.xhtml` stay failing. The engine keeps no `@namespace` table at cascade time and the HTML parser drops attribute namespaces, so this needs both.

Tracking issue: #2507.

Also still failing for another reason: `attr-number-invalidation.html` (`columns: attr(data-foo number)`) paints the same as a literal `columns: 2` on a fixed-height box, so the gap is the multi-column layout, not `attr()`.
