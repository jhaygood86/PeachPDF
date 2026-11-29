# MathML testharness triage (3550 to 3807 of 3857 subtests)

**What landed.** The failing `mathml/presentation-markup` and `mathml/relations` testharness files were each read, checked against wpt.fyi (Chrome 158, Firefox 161, Safari 27.2 runs of 2026-11-28) and either fixed, or recorded: four files no engine passes are in `wpt-expected-failures.json`, and what a browser passes but is left undone is an accepted gap.

**Traps found by running it.**
- A script-made token child (an `mtext` in an `mi`) had its box in the *holder* the token's HTML is laid out in (origin 0,0), so `getBoundingClientRect` put it in the page corner. The probe now adds the token's content origin (`CssBoxMath.TryGetHtmlContentOffset`). The origin is the *innermost* box of the token's wrapper chain, not the wrapper, or the token's own margin, border and padding are lost.
- `MathHtmlTokens` measured a right-to-left holder as 1e6 wide (content hugs the right edge of the room it was given). It now measures from the leftmost element edge; the `Size.Width` of a block in an rtl holder reads 0 in the first pass, so the extent comes from `Location.X`.
- `ProbeBounds` snapped width and height separately to 1/64 px, so the `y + height` of one box and the `y` of the next could differ by a snap. The edges are snapped now and the sizes are their differences.
- A stretchy operator's default `minsize` and its percentages are of the *glyph* (its record in the variants list, or its ink), not of the line the text is set in. A tolerance when picking a variant is wrong: `size-and-position-of-stretchy-fences-with-default-font-001` fails with one. A base glyph the font does not list is used when it is big enough.
- A zero stretch target only becomes `minsize/2` around the axis when `minsize` is written; applying it to the default made every `mover` base arrow stretch (`stretchy-mover-2a`).
- `display: block math` and `inline math` were invalid, so the declaration was dropped and the UA's `display: none` stayed (embellished-operator-003). `inline math` is `inline-block`, an atomic box that `::first-line` applies to (`first-line-first-letter-pseudo-elements-002`).
- The dictionary entry for `/` infix was in the zero-space category; WPT's `operator-dictionary.json` has 4/18 em. Infix `|` and the tilde operator (also with a combining overlay) are ForceDefault and are not looked up under another form.
- The merge of main replaced the markup the layout probe was loaded from with a tree clone; what main added around it (the size of a canvas standing in for an OffscreenCanvas, drawable-canvas boxes) has to be carried through `PipelineClone`.

**Not done** (accepted gaps in `.claude/accepted-gaps/`): `display` on MathML elements as CSS boxes, radical `rtlm` glyphs, an `accent` default from the operator dictionary, an inline-block alone on a line after `<br>`, MathML elements outside a formula, SVG `foreignObject` formulas, two stretch-size tests.

**Evidence.** mathml reftests 147, scripting 275, testharness 3807/3857; Engine.Tests, PeachBrackets.Tests, PeachPDF.Tests and Scripting.Tests green.
