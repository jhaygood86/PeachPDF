# `em` in `word-spacing`, `letter-spacing` and `text-indent` uses the element's own font size in any declaration order

An `em` in `word-spacing`, `letter-spacing` or `text-indent` was measured against the element's own `font-size` only
when it was declared after `font-size` in the same rule. Declared before it, or in a rule applied earlier (a class
rule, with the font size in an inline style), it was measured against the parent's font size: under a 16pt parent,
an 8pt element's `word-spacing: 1em` was 16pt. It is now always the element's own font size, as in browsers, and a
descendant inherits that absolute length.
