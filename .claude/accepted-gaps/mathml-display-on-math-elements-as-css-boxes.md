# `display` other than `math` on a MathML element does not lay it out as CSS boxes

`mathml/relations/css-styling/display-2.html` (17 subtests) sets `display: block`, `inline`, `table`, `flex`, `grid`, `ruby`... on `<math>`, `<mrow>` and the script and fraction elements and compares them with the same markup in `div`s: the element is then an ordinary CSS box and its children are laid out by the box model. A formula here is one box laid out by `MathLayoutEngine`, so the element's own `display` only decides how the formula as a whole sits in its container; the children are still the formula's.

Chrome passes 14 of 17, Firefox 1 and Safari 0. (Chrome in the browser pane is a usable oracle: serve a copy of the test's templates from a local server and print the rectangles of the test and reference.)

**What was tried, and what it showed (2026-11-28).**
- The island mechanism (`MathHtmlTokens.IsIsland`) already lays out an element with a block, flex, grid or inline-block display as boxes, but it lays out the element's *children* in an anonymous block holder, not the element: its own `display`, `flex-*`, `grid-*` and `column-*` never apply. A flex column came out right by luck (stacked blockified children); a grid with three 25 px columns came out as nine stacked rows (225 high where 79 is expected). Adding `table`/`inline-table` to the list made a table island 0 high for the same reason.
- To do it properly an island has to be laid out as the element itself (as `SvgForeignObjectContent` lays out its `foreignObject`), and then the formula must not wrap it in `WithBoxModel` again or paint its background and border a second time (`MathElementFragmentPainter`, `ElementRectsInPaintOrder`): its border box is the box layout's, and only its margin is the formula's. The shrink-to-fit width then has to include its own padding and border, and the fragment's origin its margin.
- A `<math>` with `display: table|flex|grid` is a `CssBoxMath`, which is one phantom word whose children are source elements or formula-only boxes. It needs a mode in which it has no formula, no phantom word and generic children (`MaterializeSource`), and a painter chosen by that mode, not by the type (`FragmentContentPainters.For`).
- `math display="block"` is not a full-width block in this engine: its box is the content's size, centered by the UA's `text-align: center` on the line of its replaced-block wrapper, where Chrome's is the width of its container with the content left aligned. That alone fails the `(mrow)` comparisons of `flexbox`, `grid` and `inline-table`.
- `display: block|inline|inline-block` on `<math>` is documented here as keeping the formula (it is centered and typeset as a formula); Chrome makes it flow layout, which stacks the formula's children. Firefox and Safari keep the formula. Following Chrome would change documents written for the documented behavior.
- `display: ruby` is not a display this engine has.

Tracking issue: not yet filed.
