# Stretchy operators stretch horizontally over and under their base

An operator that stretches along the inline axis (an arrow, a bar, a brace) in an `munder`, `mover` or `munderover` now grows to the width of the widest other child,
using the font's horizontal variants or glyph assembly, as MathML Core says. It used to keep its natural width. `minsize` and `maxsize` hold the width as they do the height.
