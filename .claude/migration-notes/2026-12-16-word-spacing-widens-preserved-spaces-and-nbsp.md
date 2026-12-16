# word-spacing now widens preserved spaces and no-break spaces

**Before:** `word-spacing` was added only to the space between two words in text whose spaces collapse. Spaces kept by
`white-space: pre` or `pre-wrap`, and every `&nbsp;`, kept their natural width, so the same text came out narrower there.

**Now:** the length is added to each of those spaces too, as browsers do, and the text is drawn with the wider gaps. Text with
`word-spacing` and preserved spaces or `&nbsp;` is wider than before, which can change where lines wrap.

**Why:** CSS Text 3 §7.1: `word-spacing` applies to every word-separator character left in the text after white-space processing,
including U+0020 and U+00A0 (issue #2561).
