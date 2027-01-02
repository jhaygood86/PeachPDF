# Comments and hidden elements no longer make table cells

**Before:** an HTML comment or a `<template>` on a line of its own inside a `<table>` or `<tr>` made an extra empty cell or row. A `<template>`, `<script>` or
`<td style="display: none">` in a row made one wherever it was, so a hidden cell still took a column. The row after an empty first `<tr></tr>` was drawn at the
top of the page. Outside tables, the spaces around a `<script>` or hidden element between two words were lost, `white-space: pre-line`
lost a line break at the start of an element or text after another space or line break (`<b>A </b>⏎<b>B</b>` was one line), a space at the start of a button or
`inline-block` after text was drawn, a hidden form control took room in vertical text, and an `inline-flex`, `inline-grid` or `inline-block` box alone on its line moved up by all of a
negative top margin.

**Now:** none of them makes a cell, row or column. An empty row takes one `border-spacing`, the space between the words is kept, `pre-line` text
can have more lines than before, and a lone box with
a negative top margin stays on its line's baseline when it is no taller than the line.

**Why:** they generate no box, and the white space between table parts is removed ([CSS 2.1 §17.2.1](https://www.w3.org/TR/CSS21/tables.html#anonymous-boxes)).
Tables with such content get narrower or shorter, as they are in a browser.
