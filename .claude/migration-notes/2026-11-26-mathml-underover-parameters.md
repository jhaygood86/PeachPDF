# MathML limits, accents and stretchy bases use the MATH parameters of their case

`munder`, `mover` and `munderover` set their scripts apart from the base by the parameters of MathML Core's three cases: an operator with `largeop` uses
the upper/lower limit constants, a horizontally stretchy operator the stretch stack constants, and anything else the over/underbar gap and extra
ascender/descender, with `accent`/`accentunder` and `AccentBaseHeight` deciding how close an accent sits. Every base used to take the limit constants, so a
plain `x` with a bar over it sat as far away as a summation limit.
