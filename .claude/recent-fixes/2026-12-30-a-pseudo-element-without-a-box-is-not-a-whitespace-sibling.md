# A pseudo-element that generates no box is not a sibling when whitespace is dropped (#2645)

**What was wrong.** With `*, *::before, *::after { box-sizing: border-box }`, a line break after `<tr>` became an extra cell, and one after
`<table>`, `<tbody>` or `<colgroup>` an extra row or column. A matched rule makes the pseudo-element's box before its `content` is known, and
`DomParser.CorrectTextBoxes` drops the ones that generate nothing. It walks from the last child, so at the whitespace the `::before` at index 0
was still there, and it counted as an inline sibling, which keeps the whitespace.

**The fix.** `GeneratesNoBox` says which boxes those are, and every test on the whitespace's siblings uses `previous`, the nearest box
below that stays, and `nextLive`, the nearest above. That replaces `i - 1`, `i == 0` and `liveCount`.

**Why not only the between-two-boxes test,** as #2645 suggested: the `::before` was also what kept the space at the start of an inline box.
`a<span> <i>b</i></span>` has the whitespace at index 1 once there is a `::before`, so the `i == 0` test for the first child no longer sees it. With only the first
test changed, that rendered as "ab", and so did a link or an `inline-block` that starts with a space. All the existing suites passed with it.

**Two more routes to the same bug,** closed by the same predicate:

- `*::marker { color: red }` made a marker box on every element. Only a list item has one (css-lists-3 §3.1), so any other is dropped here. In a
  table it became an anonymous row or cell, with or without whitespace. The marker of a `display: contents` element is lifted into its parent, so the
  test is on the element it was made for (`IsMadeFor`): in a list item it was drawn as a second bullet. That needs no
  author rule for an `<li>`: the user agent sheet's `li::marker` made one for `<li style="display: contents">`, laid out in an `<ol>` as a stray `0.`.
- `*::before { display: none }` kept its box, because the pass skips `display: none` children before it looks at `content`. The predicate is
  asked first now.

**Evidence.** 24 document shapes under 10 rule sets, each compared with the same document without the rule: 16 groups of differences on main, none now. Of the
new cases in `CorrectTextBoxesTests` and `AnonymousTableBoxIntegrationTests`, 38 fail on main; of the first 36, 29 fail with the suggested change too.

**Not done.** A comment or `<template>` between two line breaks splits the whitespace in two, and each half counts the other as an inline sibling, so
it still makes an extra cell (#2651).
