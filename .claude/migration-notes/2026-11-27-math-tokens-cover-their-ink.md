# A MathML token is as wide as its ink, and as tall as its ink up to a whole pixel

A token (`mi`, `mo`, `mn`, `mtext`, `ms`) used to be as wide as the advance of its text. A glyph that hangs past its advance (the hook of
an italic `f`, a faked italic's slant) was then drawn outside the token's box, over what is set beside it. The token is now as wide as its
text's ink reaches on the right, as Gecko sets it (Chromium and WebKit use the advance; this follows the engine that passes
`mathml/relations/css-styling/table-width-3`). A token's ink ascent is also taken up to a whole pixel, so the ink never starts above the
box whichever way the text is snapped when it is drawn. Formulas whose tokens have glyphs that overhang their advance come out a
fraction wider or taller.
