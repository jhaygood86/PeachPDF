# The font's GSUB script tag chooses the shaper for Indic text

Do not pick the Indic or Universal Shaping Engine shaper from the text's script alone. As in HarfBuzz: the first of
`xx3`, `xx2`, old tag, `DFLT`, `dflt`, `latn` in the font decides (`GsubShaper.Shape`), and a script tag that is not found
means no substitutions, never the font's first script.

Measured symptom: a `dev2` font shaped by USE put ZWNJ-after-virama and Tamil pre-base vowels in the wrong order
(k virama ra e-matra gave glyphs 11 14 7, HarfBuzz 14 11 7).

Change the shaper only against HarfBuzz's output for the same font bytes (`IndicShaperHarfBuzzTests`); its expectations
are generated, not written by hand.
