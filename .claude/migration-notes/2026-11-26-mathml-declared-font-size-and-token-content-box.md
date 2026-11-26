# A declared font-size is not scaled by math-depth; children of a padded token sit in its content box; mtable displaystyle

An element whose own `font-size` is declared (a rule, a `style` attribute or `mathsize`) keeps that size in a script position instead of being scaled down again by its
`math-depth`; elements that inherit their size are scaled as before. An inline element inside a token with padding or a border is placed inside the padding, not at the
token's outer edge. The `displaystyle` attribute of an `mtable` sets the style its cells are laid out in.
