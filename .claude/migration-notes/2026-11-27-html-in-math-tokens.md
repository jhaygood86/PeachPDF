# HTML in a MathML token is laid out as HTML

**Before:** an HTML element inside an `mi`, `mo`, `mn`, `ms` or `mtext` (a `span`, a link, a box with a size) was a MathML element for the formula: it had no layout of its own, took a share of the token's text width, and drew nothing but its background. A `<br>` and the text around it made one run of text.

**Now:** the HTML in a token is HTML: parsed by the rules for HTML (only `mglyph` and `malignmark` stay MathML, so an `mspace` in an `mtext` is an unknown HTML element), blockified, laid out by the box layout, and set by the formula as one box of the size it took. A block, an `inline-block` with a `width`, generated content and a line break in it all count. The same goes for the content of an `annotation-xml` whose `encoding` is `text/html` or `application/xhtml+xml`: a paragraph in it no longer ends the formula and the paragraph around it.
