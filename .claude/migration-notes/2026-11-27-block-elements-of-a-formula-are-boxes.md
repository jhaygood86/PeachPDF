# An element of a formula that an author made a block is laid out as a box

An `mrow` (or any element but a token) with `display: block`, `inline-block`, `flex`, `grid` or `flow-root` used to be one more row of the formula, and its `float: left`
children were taken out of it: the user agent's `float: none` was `!important` for every element of a formula. Now the element is laid out as a box, as the HTML in a token is,
and what is in it keeps its own display and float: a float floats, is drawn whole, and what follows sits beside it (MathML Core 4.1 makes a float compute to `none` only for the
math displays). The user agent's rule is no longer `!important`; a pass after the cascade (`DomParser.ResetFloatsInFormulas`) undoes an author's float on every element of a
formula that is not in such a box.
