# `display` other than `math` on a MathML element does not lay it out as CSS boxes

`mathml/relations/css-styling/display-2.html` (17 subtests) sets `display: block`, `inline`, `table`, `flex`, `grid`, `ruby`... on `<math>`, `<mrow>` and the script and fraction elements and compares them with the same markup in `div`s: the element is then an ordinary CSS box and its children are laid out by the box model. A formula here is one box laid out by `MathLayoutEngine`, so the element's own `display` only decides how the formula as a whole sits in its container; the children are still the formula's.

Chrome passes 14 of 17, Firefox 1 and Safari 0. Making an element leave the formula needs a second layout route for its subtree (the box layout of the HTML a token holds, `MathHtmlTokens`, is the nearest existing piece) and rules for what is inside it. That is a feature of its own, not a fix.

Tracking issue: not yet filed.
