# A contextual substitution that expanded its own glyph matched the added glyphs again

`GsubShaper.TryApplySequenceContextAt` resumed scanning after the last input glyph's index. When a rule's nested lookup
was a multiple substitution of that glyph into glyphs the same rule covers (glyph 300 -> 300 300), the added glyphs sat
after the resume point, matched again, and the glyph list grew until the process ran out of memory. The reported case
was a real font (Nirmala UI) shaping `CB0 CCD CB0 CC8 CB1 CA2 CB0`.

The resume point is now the last input index moved by how many glyphs the rule's lookups added or removed, so glyphs a
rule added are part of what it consumed (the HarfBuzz behavior).

Found while porting Indic shaping on `main`; this is the same fix as there, limited to the resume index. Test:
`GsubMultipleAndContextualSyntheticTests.ContextualFormat1_NestedMultipleSubstitutionOfItsOwnOutput_DoesNotMatchTheAddedGlyphsAgain`
(runs out of memory without the fix, with a 10 s timeout and a 512 MB heap limit recommended).
