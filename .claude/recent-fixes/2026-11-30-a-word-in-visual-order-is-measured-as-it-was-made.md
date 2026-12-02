# A word in visual order is measured as it was made

A layout that reorders a right-to-left line writes the word's visual text (reversed, mirrored) into `CssRectWord.Text`, keeping the text it was made with in `PreMirrorText`. A restyle that resets the measured words (`ResetDerivedStyle`) made the next layout measure `Text`, so a word of a page that was laid out again was measured from its reversed text and was a fraction of a pixel wider or narrower than in a fresh load (Hebrew words in `unicode-bidi: plaintext` boxes after a class change: 43.76 against 43.955 px). The first-line and tail re-measure already used `PreMirrorText`; `MeasureWordsSize` now does too (a preserved tab is its own branch and unchanged).

`RelaidOutRtlWordsTests` measures such a word again after a layout and compares the width. Of the 22 scripting reftests that regress when in-place updates are trusted over a rebuild, `bidi-plaintext-002/003/004` now pass.
