# The style sheet object model is in the public DOM

`CssStyleSheet`, `CssRuleList`, the `CssRule` family (`CssStyleRule`, `CssMediaRule`, `CssImportRule`, `CssFontFaceRule`, `CssKeyframesRule`...), `MediaList`, `StyleSheetList` and the rule-backed
mode of `CssStyleDeclaration` are public wrappers over the internal parsed model (`PeachBrackets.Css.Stylesheet`, `Rule`, `StyleDeclaration`); the script `CSSStyleSheet` and friends are faces
(`CssFace`) over them, and the text-based JS shim (`AdoptedSheetScripts`, `native.setAdopted`, `ScriptNode.SetAdoptedStyleSheets`) is gone.

How the engine sees a change: it still reads style *text*. An adopted sheet is read as `ToCssText()` when the box tree is built (`Node.AdoptedStyleSheetTexts`), and a `style` element whose sheet was
changed through the object model is read from `Element.SheetOverrideText` in `DomParser.CascadeParseStyles` (valid only while the element's text is the text the sheet was made from). Every change calls
`Document.NoteChanged`, which makes a host load the tree again: correct, not incremental.

Traps: the parser accepts almost any text as a rule (`insertRule("not css")` made a rule of no kind), so `CssRule.CheckIsOneRule` refuses text that is not an at-rule and does not end in `}`.
`Document.StyleSheets` also lists the `style` element the test harness's `Wrap` puts in the head: tests look the sheet up by element.

Not done: sheets of `link` elements, `styleSheet` of `@import`, an observable `adoptedStyleSheets`, original-text serialization (see the accepted gap). css-properties.json was not extended: nothing in this change needs a
per-property fact the registry does not already give (`KnowsProperty` and the value checks come from it).
