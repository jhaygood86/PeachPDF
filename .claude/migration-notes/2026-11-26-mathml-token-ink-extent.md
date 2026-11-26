# MathML token height and depth come from the glyphs' ink

A MathML token (`mi`, `mo`, `mn`, `mtext`...) used to be as tall and deep as its font's ascent and descent, whatever it held. It now reaches as high and as
low as the ink of its glyphs, as in MathML Core, so a limit over an operator, a fraction's numerator or a radical's radicand sits a little closer to what it
holds than before. A token with no outline (a space) keeps the font's own extent.
