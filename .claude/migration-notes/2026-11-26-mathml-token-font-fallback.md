# MathML token text falls back to another font per character

A MathML token (`mi`, `mo`, `mn`, `mtext`...) whose font has no glyph for a character used to be measured and drawn with the missing-glyph shape of that
font, so the token took the wrong width. It now draws that character in the font that has it (the next family of its `font-family` stack, else any
registered font), the way text outside a formula does, and the token is as wide as the runs it is drawn from.
