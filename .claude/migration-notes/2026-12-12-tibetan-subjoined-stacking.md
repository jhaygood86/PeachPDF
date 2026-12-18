# Tibetan subjoined consonants stack

Before: a Tibetan run got none of the font's presentation features, so a subjoined consonant (སྐ, རྐ, སྐུ) rendered as the base glyph followed by a separate subjoined glyph.

Now a Tibetan run requests `abvs`, `blws`, `pres` and `psts`, where Tibetan fonts do their stacking, as HarfBuzz does. There is still no Tibetan syllable reordering.