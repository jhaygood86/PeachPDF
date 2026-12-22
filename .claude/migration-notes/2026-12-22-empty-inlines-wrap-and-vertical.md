# An empty inline element wraps with the word after it, and is drawn in vertical text

**Before:** an empty inline element with padding or a border (`<span style="border-bottom:1px solid; padding-left:20mm"></span>`) right
after a space kept its room at the end of the line when the next word wrapped, and was drawn there. In a vertical writing mode it was
not drawn on its column at all. On a right-to-left line that began with one, it was drawn past the right edge of the block.

**Now:**

- When the next word (or inline-block) wraps, the empty element goes to the next line with it: it is drawn at the start of that line and the
  word follows its padding. The line before ends at its last word, which also moves that line under `text-align: right` or `center`.
- In `vertical-rl` and `vertical-lr` text its border and background are drawn on its column and its padding takes room there. A paragraph
  holding only such an element has a column of its own.
- In vertical text, `text-align` counts the padding, border and margin of the inline elements at either end of a column, whether or not they
  hold text, so an end-aligned or centered column that starts or ends with a padded element moves by that amount.
- On a right-to-left line that starts with such an element, the element is at the right edge and the text to its left.

**Why:** a line breaks at the space (CSS Text 3 §5.1), so what follows the space belongs to the next line; and an empty inline element
generates an inline box in every writing mode (CSS 2.1 §9.4.2, CSS Writing Modes 4 §4). Issues #2627 and #2628.
