# Text split by inline elements wraps as a whole

**Before:** when an element started or ended inside a piece of text with no place to end the line, as in `aaaa bbbb&nbsp;<b>cccccccc</b>` or
`aaaa bbbb<b>cccccccc</b>`, only the part before the element was checked against the line's width. The rest stayed on the line and ran past its end.

**Now:** the line ends before the whole piece, as it does for the same text with no element in it. Paragraphs that overflowed this way can get another line.
A closing bracket or quote with `hanging-punctuation: last` at the end of a block now hangs when it is all that does not fit, and no longer wraps.

**Why:** the boundary of an inline element does not change where a line may end ([CSS Text 3 §5.1](https://www.w3.org/TR/css-text-3/#line-break-details)).
