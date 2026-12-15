#!/usr/bin/env python3
"""
Generates MarkFilteringSetTest.ttf - the fixture for GPOS lookups that use a mark filtering set,
and for a `dist` advance on a Khmer mark.

Every Latin lookup below carries `UseMarkFilteringSet [grave]`, so the acute (U+0301), although it
is a mark and is covered by the lookups' own mark coverage, is not one they may position:

  * `mark` lookup MARKBASE: mark-to-base, A (U+0041) -> both marks, anchor (100, 700);
  * `mark` lookup MARKLIG: mark-to-ligature, B (U+0042, a GDEF ligature) -> both marks, (100, 700);
  * `kern` lookup CONTEXT: a chaining rule after C (U+0043) whose input is either mark, raising it
    by 50 through lookup RAISE.

So after A or B the grave is raised 700 and the acute not at all, and after C the grave is raised
50 and the acute not at all.

A mark attachment type filters the same way: `mark` lookup MARKATTACH, mark-to-base from D
(U+0044) to both marks at (100, 700), carries `MarkAttachmentType [grave]`, so after D too only
the grave is raised.

The macron (U+0304) is in the lookups' mark coverage but GDEF classes it a base, so no mark filtering
applies to it: after A, B or D it is raised 700 like the grave.

Its `khmr` script has KA (U+1780) and a reahmuk (U+17C7): a GDEF mark with no advance of its own
that a `dist` single adjustment gives an advance of 300, and a sign u (U+17BB) that `blwm` attaches below KA.

Glyph order (the tests assert these ids):

  0 .notdef   1 A   2 B   3 C   4 grave   5 acute   6 ka   7 reahmuk   8 D   9 macron   10 belowu

All glyphs are plain rectangles: only glyph identity and positions are ever asserted.

Original, hand-authored fixture (no third-party font data), released into the public domain - see
MarkFilteringSetTest.LICENSE.txt.

Regenerate with:  python3 generate_mark_filtering_set_font.py
Requires: fonttools
"""
import os

from fontTools.feaLib.builder import addOpenTypeFeaturesFromString
from fontTools.fontBuilder import FontBuilder
from fontTools.pens.ttGlyphPen import TTGlyphPen

UPEM = 1000
HERE = os.path.dirname(os.path.abspath(__file__))
OUT = os.path.join(HERE, "MarkFilteringSetTest.ttf")

# glyph name -> (cmap codepoint, advance width)
GLYPHS = {
    "A": (0x0041, 600),
    "B": (0x0042, 600),
    "C": (0x0043, 600),
    "grave": (0x0300, 0),
    "acute": (0x0301, 0),
    "ka": (0x1780, 600),
    "reahmuk": (0x17C7, 0),
    "D": (0x0044, 600),
    "macron": (0x0304, 0),
    "belowu": (0x17BB, 0),
}

FEATURES = """
languagesystem DFLT dflt;
languagesystem latn dflt;
languagesystem khmr dflt;

table GDEF {
    GlyphClassDef [A C D ka macron], [B], [grave acute reahmuk belowu], ;
} GDEF;

markClass [grave acute macron] <anchor 0 0> @TOP;
markClass [belowu] <anchor 0 0> @BOTTOM;
@FILTER = [grave];

lookup MARKBASE {
    lookupflag UseMarkFilteringSet @FILTER;
    pos base A <anchor 100 700> mark @TOP;
} MARKBASE;

lookup MARKLIG {
    lookupflag UseMarkFilteringSet @FILTER;
    pos ligature B <anchor 100 700> mark @TOP;
} MARKLIG;

lookup MARKATTACH {
    lookupflag MarkAttachmentType @FILTER;
    pos base D <anchor 100 700> mark @TOP;
} MARKATTACH;

lookup RAISE {
    pos [grave acute] <0 50 0 0>;
} RAISE;

lookup CONTEXT {
    lookupflag UseMarkFilteringSet @FILTER;
    pos C [grave acute]' lookup RAISE;
} CONTEXT;

feature mark {
    script latn;
    lookup MARKBASE;
    lookup MARKLIG;
    lookup MARKATTACH;
} mark;

feature kern {
    script latn;
    lookup CONTEXT;
} kern;

feature blwm {
    script khmr;
    pos base ka <anchor 250 -150> mark @BOTTOM;
} blwm;

feature dist {
    script khmr;
    pos reahmuk <0 0 300 0>;
} dist;
"""


def rect_glyph(width):
    pen = TTGlyphPen(None)
    pen.moveTo((50, 0))
    pen.lineTo((max(100, width - 50), 0))
    pen.lineTo((max(100, width - 50), 700))
    pen.lineTo((50, 700))
    pen.closePath()
    return pen.glyph()


def main():
    order = [".notdef"] + list(GLYPHS)
    fb = FontBuilder(UPEM, isTTF=True)
    fb.setupGlyphOrder(order)
    fb.setupCharacterMap({cp: name for name, (cp, _) in GLYPHS.items()})

    glyphs = {".notdef": rect_glyph(500)}
    metrics = {".notdef": (600, 50)}
    for name, (_, advance) in GLYPHS.items():
        glyphs[name] = rect_glyph(advance)
        metrics[name] = (advance, 50)

    fb.setupGlyf(glyphs)
    fb.setupHorizontalMetrics(metrics)
    fb.setupHorizontalHeader(ascent=800, descent=-200)
    fb.setupNameTable({
        "familyName": "Mark Filtering Set Test",
        "styleName": "Regular",
        "psName": "MarkFilteringSetTest-Regular",
    })
    fb.setupOS2(sTypoAscender=800, sTypoDescender=-200, usWinAscent=800, usWinDescent=200)
    fb.setupPost()
    addOpenTypeFeaturesFromString(fb.font, FEATURES)

    fb.save(OUT)
    print("wrote", OUT)


if __name__ == "__main__":
    main()
