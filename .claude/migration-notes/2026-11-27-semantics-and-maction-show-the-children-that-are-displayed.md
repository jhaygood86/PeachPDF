# semantics and maction lay out the children that are displayed

The user agent now hides the children of a `semantics` or `maction` after the first with a rule (`math semantics > :not(:first-child), math maction > :not(:first-child) { display: none }`,
MathML Core's user agent sheet), and the formula lays out the children that are displayed, as an `mrow` does. Before, only the first child was ever laid out, whatever an author's
`display` said. So `mspace { display: math }` on a later child (or `display: none` on the first) now takes effect, and an `annotation` given `display: initial` is drawn.
`display: math` is a new value: it is the display of a MathML element's own layout (an inline box for a non-MathML element).
