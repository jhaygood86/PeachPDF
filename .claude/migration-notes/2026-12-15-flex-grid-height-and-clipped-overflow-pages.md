# Flex/grid container height near a page foot, and pages added by clipped content

- **A flex or grid container that holds tables is as tall as its content wherever it falls on the page.** When it
  started in a band above the page foot, it could come out up to 20mm too tall although nothing split, and
  everything after it moved down; a one-page document could grow a second page. And when its content did split
  across pages, it kept its unpaginated height, so the block after it was drawn over its last rows. Both are
  fixed: the container is as tall as its content, and grows by the space a break leaves at the page foot.
- **Content an `overflow: hidden` box clips away no longer adds a page.** A page-sized sheet with
  `overflow: hidden` whose content reached past its bottom (an absolutely positioned box, a tall block, a margin)
  added a blank page after it. The clipped part is not printed, so it no longer makes a page. Content the clip does
  not apply to (an absolutely positioned box whose containing block is outside the clipping box, or a box with
  `overflow: visible`) still does.
