#!/usr/bin/env python3
"""
Generates the subsets of Noto Sans Gurmukhi, Kannada, Malayalam, Oriya, Sinhala and Telugu (OFL 1.1) the Indic and
Sinhala shaping tests use.

Each keeps the letters, vowel signs and signs that exercise the shaper (reph, pre-base and split vowel signs, half and
below-base forms, nukta, vowel constraints), the joiners and the dotted circle, with every GSUB/GPOS feature; the glyphs
those reach by substitution come with them.

Requires: fonttools.  Run:  python3 generate_indic_subsets.py path/to/folder-with-the-static-regular-fonts
"""
import os
import sys

from fontTools.subset import Options, Subsetter
from fontTools.ttLib import TTFont

# Offsets from the start of the script's Unicode block.
OFFSETS = [
    0x01, 0x02, 0x03,  # candrabindu, anusvara, visarga
    0x05, 0x06, 0x07, 0x09, 0x0E, 0x0F, 0x12, 0x13,  # independent vowels
    0x15, 0x17, 0x1A, 0x1F, 0x24, 0x26, 0x28, 0x2A, 0x2E, 0x2F, 0x30, 0x31, 0x32, 0x33, 0x37, 0x38, 0x39,  # consonants
    0x3C,  # nukta
    0x3E, 0x3F, 0x40, 0x41, 0x42, 0x43, 0x46, 0x47, 0x48, 0x4A, 0x4B, 0x4C,  # vowel signs
    0x4D,  # virama
    0x55, 0x56, 0x57,  # length marks
    0x70, 0x71, 0x72, 0x73, 0x74, 0x75,  # Gurmukhi and Oriya extras
    0x7A, 0x7B, 0x7C, 0x7D, 0x7E, 0x7F,  # Malayalam chillu letters
]
SHARED = [0x0020, 0x200C, 0x200D, 0x25CC]
BLOCKS = {"Gurmukhi": 0x0A00, "Oriya": 0x0B00, "Telugu": 0x0C00, "Kannada": 0x0C80, "Malayalam": 0x0D00}
# Sinhala does not share the other blocks' layout.
SINHALA = [
    0x0D81, 0x0D82, 0x0D83,  # candrabindu, anusvaraya, visargaya
    0x0D85, 0x0D86, 0x0D89, 0x0D8B, 0x0D8D, 0x0D8F, 0x0D91, 0x0D94,  # independent vowels
    0x0D9A, 0x0D9C, 0x0DA2, 0x0DA7, 0x0DAD, 0x0DAF, 0x0DB1, 0x0DB4, 0x0DB8, 0x0DBA, 0x0DBB, 0x0DBD, 0x0DC0, 0x0DC3, 0x0DC4, 0x0DC5,  # consonants
    0x0DB9,
    0x0DCA,  # al-lakuna
    0x0DCF, 0x0DD0, 0x0DD1, 0x0DD2, 0x0DD3, 0x0DD4, 0x0DD6, 0x0DD8, 0x0DD9, 0x0DDA, 0x0DDB, 0x0DDC, 0x0DDD, 0x0DDE, 0x0DDF,  # vowel signs
    0x0DF2, 0x0DF3, 0x0DF4,
]


def main(source_folder):
    here = os.path.dirname(os.path.abspath(__file__))
    scripts = {script: [block + o for o in OFFSETS] for script, block in BLOCKS.items()}
    scripts["Sinhala"] = SINHALA
    for script, letters in scripts.items():
        font = TTFont(os.path.join(source_folder, f"NotoSans{script}-Regular.ttf"))
        cmap = font.getBestCmap()
        codepoints = [c for c in letters + SHARED if c in cmap]

        options = Options()
        options.name_IDs = ["*"]
        options.glyph_names = True
        options.recalc_bounds = True
        options.layout_features = ["*"]
        subsetter = Subsetter(options=options)
        subsetter.populate(unicodes=codepoints)
        subsetter.subset(font)

        out = os.path.join(here, f"NotoSans{script}Subset.ttf")
        font.save(out)
        copyright_line = font["name"].getDebugName(0)
        license_text = (
            f"NotoSans{script}Subset.ttf is a subset (selected letters, vowel signs and signs of the {script} block, the joiners,\n"
            f"the dotted circle and the space, with every GSUB/GPOS feature kept) of the \"Noto Sans {script}\" font.\n"
            f"{copyright_line}\n"
            "Licensed under the SIL Open Font License, Version 1.1 (OFL-1.1). The glyph outlines are unmodified.\n\n"
            f"The font is bundled only as a test asset, for the {'Universal Shaping Engine' if script == 'Sinhala' else 'Indic shaper'}.\n\n"
            "Full license text: https://openfontlicense.org/open-font-license-official-text/\n"
            f"Source: https://fonts.google.com/noto/specimen/Noto+Sans+{script}\n"
        )
        with open(os.path.join(here, f"NotoSans{script}Subset.LICENSE.txt"), "w", encoding="utf-8", newline="\n") as f:
            f.write(license_text)
        print(f"wrote {out} ({os.path.getsize(out)} bytes), {len(codepoints)} characters")


if __name__ == "__main__":
    main(sys.argv[1])
