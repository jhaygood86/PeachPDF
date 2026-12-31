# Tab stops are exact and count the spacing of the space

Text after a preserved tab (`white-space: pre`/`pre-wrap`) used to start up to half a space off its tab stop, because the tab was rounded to whole
spaces, and `letter-spacing` pushed it further. It starts exactly on the stop now. A number `tab-size` is measured in spaces that include their
`word-spacing` and `letter-spacing`, so stops are further apart when either is set, and the spaces beside a tab get `word-spacing` too.

`word-spacing` is also added after `&nbsp;` and preserved spaces in upright vertical text, `background-clip: text` follows spaced words, and
`background-clip: text` on text holding preserved white space clips to the text (it filled the whole box).
