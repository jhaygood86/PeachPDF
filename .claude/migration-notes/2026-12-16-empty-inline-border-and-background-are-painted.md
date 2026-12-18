# An empty inline element's border and background are painted on its line

**Before:** an empty inline element (`<span style="border-bottom:1px solid; padding-left:20mm"></span>`) reserved its padding on the line,
but its border and background were drawn at the top-left corner of the page, not on the line. A paragraph holding only such a span was
zero height.

**Now:** its border, background, outline and shadow are drawn across its padding on the line, at the height a line of its text would
have, as browsers do; a fill-in or signature line drawn this way appears where it belongs. A paragraph holding only such a span is one line
tall (CSS 2.1 §9.4.2 only makes a line zero height when its empty inlines have no margin, padding or border). A right- or centre-aligned
line that ends in a padded empty span now counts the span's padding when it is aligned.

**Why:** CSS 2.1 §10.8 and Appendix E: an empty inline element still generates an inline box, painted like any other (issue #2566).
