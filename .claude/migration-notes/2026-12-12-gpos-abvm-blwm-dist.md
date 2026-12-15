# `abvm`, `blwm` and `dist` position every script, not only the Indic ones

Before: GPOS applied `abvm`, `blwm` and `dist` only to the nine Indic scripts. A Khmer or Tibetan font that positions its marks through them left those marks at the pen: in Leelawadee UI a bantoc or nikahit (ស់, សំ) sat beside its consonant.

Now these three features are applied to every run, as HarfBuzz does. A font without them is unaffected.

A contextual positioning rule no longer starts on a glyph its lookup flag skips. Without this, applying `abvm` would move Leelawadee UI's bantoc and nikahit by a lookup meant for other marks.

A mark in a Khmer run keeps its advance, as HarfBuzz's Khmer shaper zeroes none.