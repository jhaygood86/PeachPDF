# merror has its default border and background; a percentage linethickness is of the default thickness

`merror` now has the user-agent style MathML Core gives it: a 1px solid red border and a light yellow background. `getComputedStyle` answers `border-width`,
`border-color` and `border-style` for the four sides. A `linethickness` given as a percentage is now that share of the font's default rule thickness, not of
the font size.
