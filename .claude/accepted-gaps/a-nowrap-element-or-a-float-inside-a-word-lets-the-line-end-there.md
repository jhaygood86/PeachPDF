# A `nowrap` element or a float inside a word lets the line end there, or overflow

Text that an inline element splits wraps as a whole (`GluedRunWidthAfter`), but the walk stops at two things whose effect on the line is only
decided when the flow reaches them:

- **A `white-space: nowrap` element.** In a block 11 characters wide, `aaaa bbbb<b style="white-space:nowrap">cccc cc</b>` ends the first line after
  `bbbb`. There is no soft wrap opportunity between `bbbb` and `cccc` ([CSS Text 3 §5.1](https://www.w3.org/TR/css-text-3/#line-break-details)), so
  `bbbb` should move to the next line with the element.
- **A float.** `aaaa bbbb<b style="float:left">x</b>cccccc` stays on one line and runs past its end. A float is out of flow and adds no opportunity,
  so the line should end before `bbbb`.

The engine did the same before text was wrapped as a whole. A `nowrap` run is moved by `wrapNoWrapBox`, decided per box when the box is entered, and a
float changes the line's room while it is being filled, so both need more than a longer look ahead.

Tracked in #2656.
