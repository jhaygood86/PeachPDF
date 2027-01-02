# Comments and hidden elements no longer make table cells

**Before:** an HTML comment or a `<template>` on a line of its own inside a `<table>` or `<tr>` made an extra empty cell or row. A `<template>`, `<script>` or
`<td style="display: none">` in a row made one wherever it was, so a hidden cell still took a column. The row after an empty first `<tr></tr>` was drawn at the
top of the page. Outside tables, the spaces around a `<script>` or hidden element between two words were lost.

**Now:** none of them makes a cell, row or column. An empty row takes one `border-spacing`, and the space between the words is kept.

**Why:** they generate no box, and the white space between table parts is removed ([CSS 2.1 §17.2.1](https://www.w3.org/TR/CSS21/tables.html#anonymous-boxes)).
Tables with such content get narrower or shorter, as they are in a browser.
