# An `@font-face` rule whose source is a font collection draws in the face it names

Before: an `@font-face` rule whose `src` was a `.ttc`/`.otc` collection always registered the collection's first face, whatever the rule's `font-family` said. With `NotoSansCJK-Regular.ttc`, `font-family: "Noto Sans CJK KR"` (or SC, TC, HK) drew in Noto Sans CJK JP, so Korean and Chinese text took the Japanese glyph forms.

Now the rule registers the face whose family name or full name is its `font-family`, ignoring case, and still the first face when no face has that name. `PdfGenerator.AddFontFromStream`, which takes no family name, still registers the first face.
