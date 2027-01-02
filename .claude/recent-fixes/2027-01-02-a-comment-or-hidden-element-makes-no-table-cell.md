# A comment, `<template>` or hidden element between table parts makes no cell (#2651)

**What was wrong.** `<tr>⏎<!-- c -->⏎<td>` made an extra cell. The comment leaves two white-space text boxes, and `DomParser.CorrectTextBoxes` judged each by
its neighbour, so each was kept for the other. Between inline content the opposite happened with an element that is not displayed:
`<b>a</b> <script></script> <i>b</i>` lost both spaces and rendered as "ab", because a `display: none` box is not inline.

**The fix.** White space is judged by the nearest boxes on either side that are neither white space nor `display: none` (`previous`/`nextLive`), so a whole
run gets one answer, and its first box stands for it. `previous` is looked up once for each run, which keeps the pass linear. White space that is all a
table, row group or row holds is dropped (§17.2.1 rule 1.3).

**An element that is not displayed became a cell by itself**, with no white space at all: rules 2.1-2.3 wrapped it in an anonymous cell or row. They skip it
now, and rules 3.1/3.2 see past it. This is also the `display: none` cell of #2375 (its trailing `colspan` is still open). It cannot stay in the row: the table
layout finds cells by their place in `row.Boxes` and counts `_headerBox.Boxes` as rows. `SettleUndisplayedTableParts` puts it in the cell beside it.

**Do not move such a box further than that.** The first version moved it to the end of the table, and every suite passed. But forms find their controls, and the
order they are submitted in, by walking this tree: `<form style="display:table-row"><input type=hidden name=token>` lost its token, a control left its disabled
fieldset, and `id=1&qty=10&id=2&qty=20` came out with the ids last. It also made layout slow (rows × hidden children of the table: 30 s for 4,000 rows).

**What came out with it:**

- *A row without cells* had no location, so it and its group reached from the page's corner, and the next row was placed from there. `LayoutBodyRow` places it
  now. Its height is 0 and it takes one border-spacing, measured in Edge.
- *A row group without rows* is placed after the group before it (`SetRowGroupBoxDimensions`). Its white space made a row before, which gave it a place for a
  link to go to.
- *A column group with a `<template>` in it* counted it as a column.
- *`white-space: pre-line`*: `StripLeadingCollapsibleWhitespace` took a kept line break for a collapsible space after an earlier one.
- *A space that starts an inline-block* or button after text on the line was drawn. A hidden element there hid it before; `CollapseSiblingRun` drops it now.
- *A negative top margin on an atomic inline alone on its line* moved it up by all of it, and a comment beside it hid that, because its white space gave the line
  a strut. WPT's `flex-inline.html` passed only for that reason. `ApplyVerticalAlignment` gives such a line its strut; the offsets are Edge's. The line's
  height is still too tall when the box has padding (Edge 20, here 70), as before.
- *Vertical text* collected the words of `display: none` boxes, so a hidden input took the room of a visible one.

**Evidence.** 54 documents with up to 8 kinds of thing in every gap, and 900 random tables (rowspan, colspan, collapse, rtl, vertical, fixed, empty rows, with and
without line breaks): laid out the same with and without the comments and hidden elements. Four of the first set differ, each because the text or the parsed document does.

**Not done.** A row with nothing but hidden cells keeps one anonymous cell, as before, to hold them. Under a row whose cells all span it, that is one column more
than in Chrome, and in a collapsed table it still takes the width of a border.
