# A collection registered under a face's name registers that face

`FontResolver.AddFont` rebuilt every `.ttc`/`.otc` it was given from face 0. System fonts were unaffected (`ParseSystemFonts` indexes every face and `GetFont` extracts the one asked for), but an `@font-face` rule reaches `AddFont` with its own `font-family`, so naming any later face of a collection silently drew face 0. It now picks the face whose name ID 1 (family) or 4 (full name) is the registered name, through `CollectionFaceNamed`, and keeps face 0 otherwise.

Deliberately not done: registering every face of an unnamed collection from `AddFontFromStream`. Each extracted face is a standalone copy (about 16 MB for a CJK face), so ten faces cost ten times the memory for a caller that most likely wanted one.

Found by running: rendering `@font-face { font-family: "Noto Sans CJK KR"; src: url(NotoSansCJK-Regular.ttc) }` in an image with no system CJK fonts embedded `/BaseFont /Noto Sans CJK JP` for KR, SC, TC and HK; with the change each embeds its own face, and 骨 and 直 rasterise in the regional forms.

Evidence: `SfntCollectionTests` `AddFont_WithACollection_AndTheFamilyNameOfALaterFace_RegistersThatFace` and `…AndTheFullNameOfALaterFace…` fail on main and pass with the change.
