# An inline box that ends in a `<br>` does not reach the next line

**Before:** in `<span class="label">Name<br></span>next line`, the span's end padding, border and margin were added at the
start of "next line" (with a strip of its background), and that line was as tall as the span's font or line-height.

**Now:** the box ends on the line the `<br>` ends, as in browsers. Documents with this markup get a shorter line after the
break, starting at the line's own edge.

**Why:** a forced break ends the line it is on ([css-text-3 §5.5](https://www.w3.org/TR/css-text-3/#forced-line-break)).
