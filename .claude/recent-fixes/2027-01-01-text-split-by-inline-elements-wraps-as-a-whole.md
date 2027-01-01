# Text split by inline elements wraps as a whole

**Symptom:** in a 100px box, `aaaa bbbb&nbsp;<b>cccccccc</b>` and `aaaa bbbb “<b>cccccccc</b>` stayed on one line and ran past the right edge. So did
any text with an element boundary in it and no place to end the line: `aaaa bbbb<b>cccccccc</b>`, `aaaa <b>bbbb</b>, cc`.

**Cause:** `FlowBox` places one word at a time. `GluedRunWidthAfter` told it how wide the words are that have to stay with the one being placed, but
only looked at words of the same box ([2026-11-22](2026-11-22-a-word-cut-by-font-fallback-wraps-with-its-glued-fragments.md)). So `bbbb` was placed, and
`cccccccc`, with no wrap opportunity before it, had to stay on that line.

**Fix:** the walk goes on into the inline boxes that come next, and counts their padding, border and margin. It ends where the line may end, and at
what decides for itself when the flow reaches it: a forced break, a float, an atomic inline, a `white-space: nowrap` run.

**Traps:**
- **A start edge is on the line only if a word follows it.** `bbb<i>ccc</i> <b style="padding-left:12pt">dddd</b>` must not count the padding of `<b>`.
- **The end edge of the word's own box is the caller's** (`rightSpacing`), and so is that of a `box-decoration-break: clone` parent (`clonedTrailing`).
- **A word that can be hyphenated** only has to keep its shortest part before a hyphen on the line. And when the run does not fit, the word being
  placed is hyphenated before it is wrapped, so `bb&shy;bb<b>cccc</b>` ends the line with `bb-`.
- **What hangs at the end of the line** (`hanging-punctuation`, the last letter-spacing) is taken off the last word of the run.

**Not done:**
- On a line with a `::first-line` rule the walk stays in the box, as the boxes after it are not measured in that style yet.
- The vertical layout still checks one word at a time.
- A text box that starts with a hyphen (`<b>bb</b>-cc`) still has no opportunity after that hyphen: the box's text is analysed by itself.

**Evidence:** `GluedRunAcrossInlineBoxesTests` lays out the same text with and without elements in it at 18 widths, in five styles. 21 of its 22 tests
fail without the fix. `LineBreakLanguageLayoutTests` pinned the overflow and now expects the pair to move. `PeachBrackets.Engine.Tests`: 21,401 pass
on net10.0.
