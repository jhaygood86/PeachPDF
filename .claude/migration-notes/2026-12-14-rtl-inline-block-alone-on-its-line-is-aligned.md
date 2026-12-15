# An inline-block alone on a right-to-left line is aligned

**Before:** on a right-to-left line holding no text, only an `inline-block` (empty, or one whose content joins the line),
`text-align` was ignored: the box stayed at the left edge. `<div style="width:300px;direction:rtl"><span
style="display:inline-block;width:40px;height:12px"></span></div>` drew the box at 0-40px, and the same with
`text-align: center` or with the box alone on a line after a `<br>`.

**Now:** the box is aligned like any other content: at the right edge by default (start, 260-300px above), centered
under `text-align: center`. This matches Chrome.

**Why:** right-to-left lines align by their text alone, because the bidi algorithm does not reorder an inline-block
flowed into the line. A line with no text has nothing to reorder the box against, so the box now counts toward
alignment there as it does on a left-to-right line. Lines that hold text are unchanged.
