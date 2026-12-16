# A ZWJ or ZWNJ no lookup substituted is not drawn (#2594)

A font that maps U+200C/U+200D (Nirmala UI, Noto Sans Devanagari, STIX Two Math) had its glyph painted: a vertical line through
the word. `MapToGlyphs` records the mapped glyph on the joiner (`UnsubstitutedJoinerGlyph`); while the glyph is unchanged it
takes no advance (cancelled before GPOS) and is dropped with the other hidden ignorables. A ligature or multiple substitution
makes a new `PlacedGlyph`, and a single substitution changes the index, so all three keep their result.

Limited to the two joiners: the soft hyphen is default-ignorable too and fonts draw it on purpose. The bundled Indic subsets do
not map the joiners, so the regression tests use STIX Two Math; the Devanagari case was checked by rasterizing Nirmala UI.
