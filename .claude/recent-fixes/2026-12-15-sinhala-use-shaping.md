# Sinhala shaping (issue #2587)

The Indic shaper port had already covered five of the issue's six scripts. Sinhala is HarfBuzz's USE, so it needed
`UseShapedScripts`, the `HVM` category (al-lakuna) and a USE stage that carries each glyph's category in
`ShapingGlyphState`: keying by `ClusterStart` cannot describe the parts of a split vowel.

Found by comparing 22,000 strings with uharfbuzz (Noto Sans Sinhala and Nirmala UI), not by reading:

- USE zeroes mark advances by GDEF **before** positioning and does not move the glyph when the font has GPOS. The late
  fallback (`ZeroMarkAdvances`) moved it back over the base a second time.
- U+25CC is a base (`B`), not `GB`: only `B` follows a halant in a conjunct.
- A ZWNJ before a mark is invisible to the syllable grammar; any other lone ZWNJ is a broken cluster.
- The presentation features are applied after the reorder with ZWNJ skipped in context and ZWJ not.
- A font with only `DFLT`/`latn` gets no USE, as in HarfBuzz.
- A harness using `guess_segment_properties` on a lone joiner picks the default shaper: set the script explicitly.
