# An `iframe` no longer matches `:link`, so the user-agent underline no longer reaches it

**Before** (v0.10.1): the user-agent sheet's `:link, :visited { text-decoration: underline }` matched an `iframe` box, because `:link` was answered by whether a box is clickable and a frame is (it carries a link
annotation). An `iframe` therefore had `text-decoration-line: underline` in its computed style, and what inherits from it saw that.

**Now**: `:link` is the source anchor of a hyperlink - an `a` (HTML, SVG or MathML) with an `href` - for a box as for an element, so an `iframe` does not match it and keeps `text-decoration-line: none`. The frame is still
clickable (its link annotation is unchanged).

**Why**: the element cascade (the cascade the engine now runs over the DOM) matches elements, which are not clickable, and the standard's `:link` does not select an `iframe`. The 267 showcases render to identical PDFs with and
without the change; only a document that reads the computed `text-decoration-line` of an `iframe`, or styles through it, can see it.
