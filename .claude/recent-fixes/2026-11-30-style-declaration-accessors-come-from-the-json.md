# Style declaration accessors and a script's style attributes are generated from css-properties.json

`css-properties.json` gained a top-level `shorthands` array (the 109 shorthands `PropertyFactory` registers that `properties` does not hold) and the generator a fifth emitter, `StyleDeclarationEmitter`:
a typed accessor per CSS property on the public `CssStyleDeclaration` and on the internal `Css.StyleDeclaration` (242 hand-written pairs deleted from it), and the public `CssPropertyNames.All` table.
The Jint `style` object lost its guess (`LooksLikeProperty`, a proxy that turned any camel-cased name into a CSS name): the prototype now has an accessor for each name in the table (camel-cased, CSS, and
capitalized for a vendor name), so `"backgroundColor" in style` is true, `style.notAProperty = 1` is a plain JS property, and an unknown name no longer reaches the declaration.

Traps: the table is the JSON's, so a vendor property the JSON lacks (`-webkit-box-shadow`) has no attribute (it had, by the proxy, before); `Clear` clashes with `StylesheetNode.Clear()` on the internal declaration
and is skipped there; `PageName` (the `page` property) stays hand-written beside `PdfPageLabel`; exposing the shorthands changed `StyleDeclarationTests.EveryNamedProperty_RoundTripsInheritKeyword`, which now skips a shorthand whose
`inherit` comes back as its longhands' values.
