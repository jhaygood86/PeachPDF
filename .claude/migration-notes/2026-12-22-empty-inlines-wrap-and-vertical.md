# An empty inline element is on one line when the next word wraps, and is drawn in vertical text

**Before:** when the word after a space and an empty inline element (`some words <span style="padding-left:20mm; border-bottom:1px solid"></span>wrapping`)
wrapped, the element was drawn at the end of the first line but made the *second* line taller. With an inline element around it and the word
(`words <b><span ...></span>wrapping</b>`) it was still drawn on the first line, away from the `<b>` it is in. In a vertical writing mode it was
not drawn on its column at all. On a right-to-left line that began with one, it was drawn past the right edge of the block. A line ending in one
at the foot of a page indented the first line of the next page by its padding.

**Now:**

- The element is on one line, drawn there and counted in that line's height. That is the first line, unless an inline element that opens after
  the space holds both it and the word: that element starts the next line, with the empty one in it and the word after its padding.
- In `vertical-rl` and `vertical-lr` text its border and background are drawn on its column, its padding takes room there, and the same rule
  says which column it is on. A paragraph holding only such an element has a column of its own.
- In vertical text a column that starts or ends with a padded or bordered inline element keeps that room when it is aligned, whether or not the
  element holds text, so such a column can move by that amount.
- On a right-to-left line that starts with such an element, the element is at the right edge and the text to its left; on one that ends with it, the text
  is at the right edge and the element to its left.
- White space at the end of a line counts there, not on the next line, for the height of the inline element it is in: a line can get taller, or the one
  after it shorter, where an inline element with a larger font starts or ends at the break.
- The next page's first line starts at the edge.

**Why:** an empty inline element generates one inline box, in every writing mode (CSS 2.1 §9.4.2, CSS Writing Modes 4 §4). CSS Text 3 §5.1 does not
say on which side of it the line breaks, and the result is Chrome's. Issues #2627 and #2628.
