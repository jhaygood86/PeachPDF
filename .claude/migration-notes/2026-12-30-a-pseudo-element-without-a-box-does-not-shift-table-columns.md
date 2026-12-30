# A `*::before` or `*::marker` rule no longer shifts table columns

**Before:** with a reset such as `*, *::before, *::after { box-sizing: border-box }`, a line break after `<tr>`, `<colgroup>`, `<tbody>` or `<table>`
became an extra empty cell or row, so cells and column widths moved one column over or the table grew. `*::marker { … }` did it too.

**Now:** a pseudo-element that generates no box has no effect on layout: a `::before`/`::after` without `content` or with `display: none`, and
`::marker` on anything that is not a list item, so `li { display: block }` shows no bullet even with a `::marker` rule or `list-style-position: inside`.
An `<li style="display: contents">` has no marker either, with no rule for it at all: in an `<ol>` it used to print a stray `0.`.

**Why:** the whitespace is removed ([CSS 2.1 §17.2.1](https://www.w3.org/TR/CSS21/tables.html#anonymous-boxes)), and those pseudo-elements generate no box.
