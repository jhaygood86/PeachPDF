# Devanagari ra-phala conjuncts form with fonts that keep their features under `dev2`

Before: GSUB and GPOS looked up the old-style Indic script tag (`deva`, `beng`, `gujr`, ...) first. A font that registers its full feature set under the new-style tag (`dev2`, `bng2`, `gjr2`, ...), as Noto Sans Devanagari does, was shaped with whatever its old-style script held. In Noto Sans Devanagari that has no `rkrf`, so त्र, क्र and प्र rendered as a half form followed by a full RA.

Now the new-style tag is tried first and the old-style tag second, as HarfBuzz does. A font with only the old-style script is shaped as before.