# Kerning across a place a line may end

A word is split at each place a line may end and measured on its own (`CssBox.MeasureWordsSize`), so `annotation-xml` was `annotation-` plus
`xml` and the font's kerning for the pair `-x` was lost: 193.32 wide at 40 px against 192.9 for the same text shaped whole (a non-breaking
hyphen, or the same text in an `mtext`). `white-space: nowrap` did not help - the split is of the words, not of the line.

`KerningWithNextWord` adds, to the first word's width, what the pair measures whole minus what the two measure apart, when the words touch
(no space between them), share a font and no letter spacing applies, and neither end is a character of a script that breaks everywhere (CJK:
a measurement per pair there would cost a lot and kern nothing). The second word then starts where the whole run puts it. Not done: a line
that breaks at the hyphen keeps the kerning in the first word's width (a fraction of a pixel at the line's end), and a ligature or contextual
form across the split is still lost.

Found through `mathml/relations/text-and-math/non-mathml-children-in-annotation.tentative`, whose second formula was 0.3 pt wider than the
`mtext` reference. No WPT count moved in either mode (every module at its floor); the three suites pass.
