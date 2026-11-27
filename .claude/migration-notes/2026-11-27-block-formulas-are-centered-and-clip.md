# A block formula is centered, clips with `overflow`, and is no longer pushed down by its padding

Three things a `<math display="block">` (or `display: block` on a `math`) did wrong:

- It was drawn at the start of its box. It is now centered in the box when it fits, and when it does not it is held to the start edge (the
  left, or the right under `direction: rtl` with the formula overflowing to the left), so that all of it can be reached by scrolling
  (MathML Core, `display: block math`).
- `overflow` on the formula did nothing to what is in it. A formula whose `overflow` clips now holds its content to its padding box.
- Its top padding was added twice when it was painted (the box and its content agreed on where the content is, the paint added the padding
  again), so a block formula with padding sat lower than the same formula in a padded block. It is drawn where its box says it is.
