# Sinhala text is shaped

Before, Sinhala got no syllable shaping: a pre-base vowel sign was drawn after its consonant, two-part vowels were not
split, and conjuncts made with al-lakuna and ZWJ did not reorder correctly. It is now shaped as HarfBuzz (so Chrome and
Firefox) shapes it, in HTML and SVG text.

Text in a Devanagari, Bengali, Gujarati or Tamil font with a version 3 script tag also changes: split vowel signs,
vowel constraints and the dotted circle are applied, and a mark's advance is removed before positioning.
