#!/usr/bin/env python3
"""
Generates NotoSerifTibetanSubset.ttf: a small subset of Google's Noto Serif Tibetan (OFL 1.1),
used to verify that Tibetan runs get the font's abvs/blws stacking (a subjoined consonant such as
SUBJOINED KA under SA, སྐ, ligating into one glyph) - against real glyphs rather than synthetic tables.

Keeps KA/GA/DA/BA/RA/SA, the subjoined KA/GA, vowel signs I/U/E/O, TSHEG, space, digits and basic
Latin, with every layout feature preserved.

Requires: fonttools.  Run:  python3 generate_tibetan_subset.py path/to/NotoSerifTibetan-Regular.ttf
Output:   NotoSerifTibetanSubset.ttf (next to this script)
"""
import os
import sys

from fontTools.subset import Options, Subsetter
from fontTools.ttLib import TTFont

# KA(0F40), GA(0F42), DA(0F51), BA(0F56), RA(0F62), SA(0F66), SUBJOINED KA(0F90), SUBJOINED GA(0F92),
# VOWEL SIGN I(0F72), U(0F74), E(0F7A), O(0F7C), TSHEG(0F0B)
TIBETAN_CODEPOINTS = [0x0F40, 0x0F42, 0x0F51, 0x0F56, 0x0F62, 0x0F66, 0x0F90, 0x0F92,
                      0x0F72, 0x0F74, 0x0F7A, 0x0F7C, 0x0F0B]
BASIC = [0x20] + list(range(0x30, 0x3A)) + list(range(0x41, 0x5B)) + list(range(0x61, 0x7B))

def main():
    font = TTFont(sys.argv[1])
    options = Options()
    options.layout_features = ['*']
    options.name_IDs = ['*']
    options.notdef_outline = True
    subsetter = Subsetter(options)
    subsetter.populate(unicodes=TIBETAN_CODEPOINTS + BASIC)
    subsetter.subset(font)
    font.save(os.path.join(os.path.dirname(os.path.abspath(__file__)), 'NotoSerifTibetanSubset.ttf'))

if __name__ == '__main__':
    main()
