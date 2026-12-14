# Indic scripts are shaped as HarfBuzz shapes them

**Before:** Devanagari, Bengali, Gujarati and Tamil were shaped by the Universal Shaping Engine whatever the font said,
and Gurmukhi, Kannada, Malayalam, Oriya and Telugu got no script shaping: a pre-base vowel sign stayed after its
consonant, there was no reph, and two-part vowel signs and many conjuncts did not form.

**Now:** all nine are shaped with the shaper HarfBuzz (so Chrome and Firefox) picks for the font. Glyphs and positions
change for text in these scripts: word widths, and so line breaks, can differ. Broken syllables (a vowel sign with no
consonant) show a dotted circle when the font has one.

Also changed for every script, matching HarfBuzz: pair positioning now passes over the marks a lookup ignores (kerning
across a combining mark applies to the letters around it); a mark attaches to the base before it even when the lookup does
not filter out other marks, so a second mark is placed too; a mark positioning lookup no longer moves a mark its own flags
filter out; and a contextual substitution that inserts glyphs no longer matches them again.

A word in an Indic or Khmer script now carries its own text in the PDF (`/ActualText`), so copying and searching give the
characters as written. Before, a pre-base vowel sign came out before its consonant.
