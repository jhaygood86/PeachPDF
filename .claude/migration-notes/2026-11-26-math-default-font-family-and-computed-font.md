# The default font-family of math is the math generic; computed font-family and font-size answer as declared

A `math` element no longer inherits the page's `font-family`: its default is the `math` generic family, which falls back to the default font when no installed font has
a MATH table. `getComputedStyle` answers the font-family as declared or inherited (not the face the engine drew with), and a font-size inside a formula with the
`math-depth` scaling applied, an accent over or under script not counting as a level.
