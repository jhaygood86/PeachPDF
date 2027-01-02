# A comment, `<template>` or hidden element between table parts makes no cell (#2651)

**What was wrong.** `<tr>⏎<!-- c -->⏎<td>` made an extra cell. The comment leaves two white-space text boxes, and `DomParser.CorrectTextBoxes` judged each by
its neighbour, so each was kept for the other. Between inline content the opposite happened with an element that is not displayed:
`<b>a</b> <script></script> <i>b</i>` lost both spaces and rendered as "ab", because a `display: none` box is not inline.

**The fix.** White space is judged by the nearest boxes on either side that are neither white space nor `display: none`
(`previous`/`nextLive`), so a whole run gets one answer. `previous` is looked up once for each run, which keeps the pass linear.

**What the comparison showed beyond the issue.** Documents were laid out with a comment, `<template>`, `<script>` or hidden element in every gap, and without:

- *An element that is not displayed became a cell by itself*, with no white space at all: rules 2.1-2.3 of CSS 2.1 §17.2.1 wrapped it in an anonymous cell or
  row. They skip it now, and rules 3.1/3.2 see past it. This is also the `display: none` cell of #2375 (its trailing `colspan` is still open).
- *The table layout indexes cells by their place in `row.Boxes`* and counts `_headerBox.Boxes` as rows, so a hidden child left there still took a column.
  `CorrectAnonymousTablesRemoveIrrelevantBoxes` moves it to what holds the rows. **Do not leave a `display: none` box in a row or row group.**
- *A column group with a `<template>` in it* counted it as a column.
- *A row without cells* left `MaxBottom` at 0 when it came first, so the next row was placed from the top of the page. That was there for `<tr></tr>`, and
  `<tr><td hidden></td></tr>` would have started to hit it. Its height is 0 and it takes one border-spacing, measured in Edge.

**Evidence.** 54 documents, up to 8 variants each. Main had 31 groups of differences in the first 47; 4 are left in all, each
expected: two change the text itself, a `<script>` closes a `<colgroup>` in the parser, and `white-space: pre-line` is below.

**Not done.** In `white-space: pre-line`, two line breaks with a comment between them still give one line break where Chrome gives two; that is the line layout, not this pass.
