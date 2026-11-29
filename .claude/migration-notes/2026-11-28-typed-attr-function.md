# `attr()` with a type or a fallback is read, and `<` no longer swallows the next character

Before: `attr(data-w px)`, `attr(data-c type(<color>), red)`, `attr(x raw-string)` and `attr(x, "fallback")` were not understood. In `content` the fallback was ignored and an absent attribute gave nothing; elsewhere the declaration was dropped. The CSS lexer also lost the character after a `<` that was not followed by `!` or `=`, so `type(<color>)` read as `type(<olor>)`.

Now: those forms are substituted when the value is computed (see the `attr()` row of the substitution table in html-css-support), so a document that used them draws what a browser draws. A present but empty attribute is an empty string, not the fallback. The bare `attr(name)` in `content` is unchanged.
