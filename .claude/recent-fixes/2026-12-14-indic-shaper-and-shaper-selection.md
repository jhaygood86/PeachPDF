# The HarfBuzz Indic shaper, and choosing the shaper by the font's script tag

`Internal/Text/Shaping/Indic/` ports `hb-ot-shaper-indic` at HarfBuzz ae8e111455a4. `GsubShaper.Shape` routes a run whose
`ScriptTag` is one of the nine old Indic tags by the GSUB script tag the font has, as `hb-ot-shaper.hh` does: DFLT/latn is
the default shaper, a tag ending in 3 is USE, anything else (including none) is Indic; a tag not ending in 2 means the old
specification.

**The load-bearing idea** is `LookupScope`: a feature applies only to glyphs carrying its mask, may be confined to a
syllable, and treats ZWJ/ZWNJ as HarfBuzz's skipping iterator does. Without masks `half`, `blwf` and `pref` fire on the
wrong consonants.

**Found by running it against HarfBuzz** (random strings over each script's block, two fonts per script, 108,000 cases,
glyph ids and positions), not by reading:

- A font with none of the script tags gets no GSUB features at all; our `FindScript` fallback to the first script record
  applied features HarfBuzz does not.
- A contextual lookup nesting a multiple substitution matched its own output again and allocated without limit
  (`CB0 CCD CB0 CC8 CB1 CA2 CB0` in Nirmala UI). The rule now consumes the glyphs its lookups added.
- GPOS: pair lookups ignored `lookupFlag`; mark-to-base searched with the lookup's flags instead of ignoring marks; the
  attached mark was not checked against its lookup's flags; joiners were not passed over.
- Indic marks keep their advance (HarfBuzz zeroes none for this shaper).
- Telugu needs HarfBuzz's substitute combining classes for U+0C55/U+0C56 (4 and 5).

**Known differences left:** in a handful of strings with a stray joiner before a mark on an inserted dotted circle the mark
offset differs. The installed uharfbuzz 0.56.1 (HarfBuzz 14.4.0) does not recompose a lone U+0929/0931/0934; HarfBuzz main
does, and so do we. The version 3 (USE) route uses the existing USE port, which has no vowel constraints or split-vowel
decomposition.

**Evidence:** `IndicShaperHarfBuzzTests` holds about 2,000 expectations generated from HarfBuzz, including fonts with their
script tags renamed to force each route.

**Text extraction.** Reordering puts glyphs in another order than the text, so `PdfGraphicsRenderer` marks every Indic and
Khmer word with `/ActualText`. A narrower rule (only runs whose clusters go backwards) was tried: PDFium still broke
"ગુજરાતી", which has no reordering but a mark placed back over its consonant. MuPDF repeats the last letters of some
marked words (its own matching of replacement text against glyph text); PDFium extracts them correctly, and splitting the
span made PDFium insert spaces instead.

**Hostile text.** Review found quadratic work the port had added: a mark searching back over every mark for its base, a
reorder or inserted circle shifting the whole run, and normalization inserting into the list. Each is now linear (the base
search is remembered per lookup pass, as HarfBuzz does). The lookup caches are keyed without the per-character category
lists, which compare by reference and grew one never-dropped entry per word.

The installed HarfBuzz (14.4.0) puts the dotted circle of a broken syllable before a Ra+Halant; HarfBuzz main puts it
after, so that the reph can form on it, and so do we.
