#!/usr/bin/env python3
"""
Generates IndicMaskedFeaturesTest.ttf - the fixture for the Devanagari features HarfBuzz's Indic
shaper confines to part of a syllable (`half`, `pstf`, `rphf`), for joiners blocking them, and for
a mark keeping its advance in an Indic run.

It is shaped like Nirmala UI in the ways that matter:

  * its only script is the new-style `dev2` (no `deva`, no `DFLT`), so the shaper must try the
    new-style tag first to shape it at all;
  * `half` ligates every consonant + virama and `pstf` every virama + ya, with no context, so only
    the shaper keeps a word-final virama, a virama before a ZWNJ, and a ya before the base out of
    them;
  * `rphf` ligates ra + virama, with no context, so only the shaper keeps a word-final र् a ra;
  * it maps neither ZWJ nor ZWNJ, so a joiner reaches GSUB as a hidden ignorable;
  * the visarga is a GDEF mark with an advance of its own (272), as Noto Sans Devanagari's is. It
    has no `dist` adjustment: MarkFilteringSetTest.ttf tests `dist` on an Indic run.

Glyph order (the tests assert these ids):

  0 .notdef   1 ka   2 ssa   3 ra   4 ya   5 virama   6 visarga
  7 ka_half   8 ssa_half   9 reph   10 ya_pstf   11 ka_ra
  12 ta   13 pa   14 nukta   15 ta_half   16 pa_half

Lookups, in this order: pa -> pa_half (applied only through half's chaining rule), rphf
(ra virama), rkrf (ka virama ra), pstf (virama ya), then half's three: ligatures (ka virama,
ssa virama), a single substitution (ta -> ta_half, which leaves the virama), and a chaining
context (pa before a virama -> pa_half, which leaves it too). The three kinds of `half` lookup are
those a font can give a half form with. All glyphs are plain rectangles: only glyph identity and
advances are ever asserted.

Original, hand-authored fixture (no third-party font data), released into the public domain - see
IndicMaskedFeaturesTest.LICENSE.txt.

Regenerate with:  python3 generate_indic_masked_features_font.py
Requires: fonttools
"""
import os

from fontTools.feaLib.builder import addOpenTypeFeaturesFromString
from fontTools.fontBuilder import FontBuilder
from fontTools.pens.ttGlyphPen import TTGlyphPen

UPEM = 1000
HERE = os.path.dirname(os.path.abspath(__file__))
OUT = os.path.join(HERE, "IndicMaskedFeaturesTest.ttf")

# glyph name -> (cmap codepoint or None, advance width)
GLYPHS = {
    "ka": (0x0915, 600),
    "ssa": (0x0937, 600),
    "ra": (0x0930, 500),
    "ya": (0x092F, 550),
    "virama": (0x094D, 0),
    "visarga": (0x0903, 272),
    "ka_half": (None, 350),
    "ssa_half": (None, 350),
    "reph": (None, 0),
    "ya_pstf": (None, 300),
    "ka_ra": (None, 650),
    "ta": (0x0924, 600),
    "pa": (0x092A, 600),
    "nukta": (0x093C, 0),
    "ta_half": (None, 350),
    "pa_half": (None, 350),
}

FEATURES = """
languagesystem dev2 dflt;

table GDEF {
    GlyphClassDef [ka ssa ra ya ka_half ssa_half reph ya_pstf ka_ra ta pa ta_half pa_half], , [virama visarga nukta], ;
} GDEF;

lookup PA_HALF {
    sub pa by pa_half;
} PA_HALF;

feature rphf {
    script dev2;
    sub ra virama by reph;
} rphf;

feature rkrf {
    script dev2;
    sub ka virama ra by ka_ra;
} rkrf;

feature pstf {
    script dev2;
    sub virama ya by ya_pstf;
} pstf;

feature half {
    script dev2;
    lookup HALF_LIGATURES {
        sub ka virama by ka_half;
        sub ssa virama by ssa_half;
    } HALF_LIGATURES;
    lookup HALF_SINGLE {
        sub ta by ta_half;
    } HALF_SINGLE;
    lookup HALF_CONTEXT {
        sub pa' lookup PA_HALF virama;
    } HALF_CONTEXT;
} half;
"""


def rect_glyph(width):
    pen = TTGlyphPen(None)
    if width > 0:
        pen.moveTo((50, 0))
        pen.lineTo((max(60, width - 50), 0))
        pen.lineTo((max(60, width - 50), 700))
        pen.lineTo((50, 700))
        pen.closePath()
    return pen.glyph()


def main():
    order = [".notdef"] + list(GLYPHS)
    fb = FontBuilder(UPEM, isTTF=True)
    fb.setupGlyphOrder(order)
    # ZWJ and ZWNJ are deliberately absent - see this script's own docstring.
    fb.setupCharacterMap({cp: name for name, (cp, _) in GLYPHS.items() if cp is not None})

    glyphs = {".notdef": rect_glyph(500)}
    metrics = {".notdef": (600, 50)}
    for name, (_, advance) in GLYPHS.items():
        glyphs[name] = rect_glyph(advance)
        metrics[name] = (advance, 50 if advance > 0 else 0)

    fb.setupGlyf(glyphs)
    fb.setupHorizontalMetrics(metrics)
    fb.setupHorizontalHeader(ascent=800, descent=-200)
    fb.setupNameTable({
        "familyName": "Indic Masked Features Test",
        "styleName": "Regular",
        "psName": "IndicMaskedFeaturesTest-Regular",
    })
    fb.setupOS2(sTypoAscender=800, sTypoDescender=-200, usWinAscent=800, usWinDescent=200)
    fb.setupPost()
    addOpenTypeFeaturesFromString(fb.font, FEATURES)

    fb.save(OUT)
    print("wrote", OUT)


if __name__ == "__main__":
    main()
