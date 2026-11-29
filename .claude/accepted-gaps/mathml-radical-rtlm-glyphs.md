# The radical sign is not shaped with `rtlm` in a right-to-left formula

`mathml/presentation-markup/radicals/glyph-level-mirroring.html` expects the radical sign of an `msqrt`/`mroot` under `dir="rtl"` to use the font's `rtlm` substitute, with its size variants and assembly. Operators with a Unicode mirror image are mirrored (`GlyphText` in `MathLayoutEngine`), but a glyph that only the font's `rtlm` feature mirrors needs the shaper asked for that feature and the MATH variants of the substituted glyph looked up. Chrome and Firefox pass, Safari 1 of 2.

Tracking issue: not yet filed.
