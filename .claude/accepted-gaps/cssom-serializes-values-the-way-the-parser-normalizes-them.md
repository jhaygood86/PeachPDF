# The style sheet object model writes values as the parser normalized them

`CssRule.CssText`, `CssStyleSheet.ToCssText()` and `CssStyleDeclaration.GetPropertyValue` on a rule write what the CSS parser kept, which is not always what the author wrote:
a named color is stored as `rgb(r, g, b)` (`color: red` reads back `rgb(255, 0, 0)`; see the value normalization notes in CLAUDE.md), and the block layout of `cssText` is the model's
(`p { color: rgb(255, 0, 0) }`), not the standard's serialization. A selector list is written with `, ` between selectors by `CssStyleRule.SelectorText` only (the engine's own selector text
has no space, and the text of a whole rule keeps that).

Why not fixed: the normalization happens in the converters the cascade reads, and keeping the author's text beside the parsed value is a model change of its own.

The sheet of a `link` element is not among `Document.StyleSheets`: the cascade fetches and parses it from the box tree, so there is no sheet object to hand out. `@import` rules have no
`styleSheet`. `adoptedStyleSheets` is a plain list property, not an observable array: `push` on the list a script reads does not adopt anything.
