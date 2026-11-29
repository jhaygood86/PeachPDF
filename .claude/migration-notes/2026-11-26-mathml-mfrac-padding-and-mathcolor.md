# mfrac has its default inline padding; mathcolor is inherited

An `mfrac` has the 1px of padding at each inline end that the MathML Core user-agent sheet gives it (a fraction that is invalid and lays out as an `mrow` keeps it), so a
fraction is 2px wider than it was. `mathcolor` on an element colors what it holds, as the `color` property it stands for does; a child with no color of its own used
to keep the formula's color.
