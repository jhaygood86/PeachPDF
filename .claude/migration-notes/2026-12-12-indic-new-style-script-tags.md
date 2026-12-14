# Devanagari, Bengali, Gujarati and Tamil shape with fonts that keep their features under the new-style script tag

Before: GSUB and GPOS looked up the old-style Indic script tag (`deva`, `beng`, `gujr`, ...) first. A font that registers its full feature set under the new-style tag (`dev2`, `bng2`, `gjr2`, ...), as Noto Sans Devanagari does, was shaped with whatever its old-style script held. In Noto Sans Devanagari that has no `rkrf`, so त्र, क्र and प्र rendered as a half form followed by a full RA. A font with only new-style scripts, such as Nirmala UI, was not shaped as Indic at all.

Now the new-style tag is tried first and the old-style tag second, as HarfBuzz does. A font with only the old-style script is shaped as before.

Shaping such fonts also follows HarfBuzz's Indic shaper in four ways that fonts like Nirmala UI rely on, because their lookups have no context of their own:

- `half` applies only to a consonant before the syllable's base. A word-final virama (महान्) and a virama before a ZWNJ (क्‌ष) stay visible instead of becoming a dangling half form.
- `pstf` applies only after the base, so a ya before the base (ক্য্ল) keeps its virama.
- `rphf` applies only to a ra and virama followed by another consonant, so a word-final र् is no reph.
- ZWJ, ZWNJ and CGJ block `rphf` and the basic features even when the font has no glyph for them, so क्‍र does not form the rakar conjunct across the ZWJ.

A mark in a Devanagari, Bengali, Gujarati, Tamil or Khmer run keeps its advance, as HarfBuzz's Indic and Khmer shapers zero none: a visarga is no longer drawn over its consonant.
