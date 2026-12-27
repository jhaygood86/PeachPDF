# An inline box ends on the line its last forced break closes

**Symptom:** `<span style="font-size:17pt; padding:0 7px; background:#fff0a8">Name<br></span>next line` drew a strip of
the span's background in front of "next line", pushed that line in by the span's end padding (5.25pt) and made it as
tall as the span's font (6.3pt lower than Chromium). `<span>Name</span><br>next line` was right.

**Cause:** the break's word sits on the line it *opens*
([the invariant](../invariants/inline-a-forced-break-word-sits-on-the-line-it-opens.md)). When the break is the last
thing in an inline box, three places read that word as "the box is on this line":
- `FlowBox` / `FinalizeFlowBoxExit` closed the box there: `LastHostingLineBox`, and the advance by its end spacing.
- `LineBoxContributionOf` sized the new line from the box's font and line-height.
- `FirstNonReplacedWordOf` aligned the box's (empty) piece on the new line's baseline.

**Fix:** `EndsWithForcedBreak(box, marker)` asks whether the break is the box's last content, and `EndedOnTheLineBefore`
asks the same for the box being closed. The box is then closed on the line the break ended. The vertical layout already
did this (its `<br>` branch stamps `LastHostingLineBox` before it opens the next column).

**Traps:**
- **The break's word is grown twice**, before the wrap for the line it closes and after it for the line it opens. Only the
  second must leave the box out, or `<span style="line-height:40pt">Name<br></span>` loses its height on its own line.
- **White space after the break** (`Name<br> </span>`) is an anonymous box with no word, which `PlaceEmptyInline` took for
  an empty inline of the span and grew the new line with. It is collapsed away at a line's beginning, so it is skipped.
- **An empty `::before`/`::after`** (`content: ''`) has no tag and no word either, but it is content with its own padding and
  background on the new line. `IsCollapsedWhiteSpace` leaves pseudo-elements out.
- **The `<br>`'s own box** also "ends with" its break, but its word is on the new line and has to be aligned there:
  `FirstNonReplacedWordOf` leaves out only the boxes around it. Skipping it too left the word off the baseline and broke widows.
- **A real empty inline after the break** (`<br><b style="padding:0 9pt"></b></span>`) is content: the box goes on.

**Not done, the same before and after:** a box that *begins* with a break (`before<span><br>text</span>`) is still opened on
the new line rather than the one the break ends; a `box-decoration-break: clone` box still reserves its start edge on the new line.

**Evidence:** Chromium's PDFs of 25 shapes (nested, list item, table cell, flex item, justified, `vertical-align`, `line-height`,
`::first-line`, right to left, quirks mode, several page-break positions). `ForcedBreakEndingAnInlineTests` compares both markups.
