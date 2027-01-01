#!/usr/bin/env python3
"""
Generates the subsets the web-platform-tests runner (src/harness/PeachBrackets.WptRunner) falls back to for a character the Liberation
faces lack, now that it draws with no access to the machine's fonts: a reftest set in Japanese, Khmer, Thai or a stretched math operator
then looks the same on every machine. All four are SIL OFL 1.1 (see the *.LICENSE.txt files beside them).

  NotoSansCJKWptSubset.ttf   Noto Sans CJK JP: kana, CJK punctuation, the Han characters the css-text tests use
  NotoSansKhmerWptSubset.ttf Noto Sans Khmer: the Khmer block
  NotoSansThaiWptSubset.ttf  Noto Sans Thai: the Thai block
  NotoSansMyanmarWptSubset.ttf Noto Sans Myanmar: the Myanmar block
  NotoSansWptSubset.ttf      Noto Sans: Latin (with its extensions), IPA, Greek, Cyrillic and general punctuation, for the tests whose font list names
                             Noto Sans

Requires: fonttools.  Run:
  python3 generate_wpt_fallback_subsets.py <wpt checkout> <NotoSansCJK-Regular.ttc> <NotoSansKhmer-Regular.ttf> <NotoSansThai-Regular.ttf> <NotoSans-Regular.ttf> <NotoSansMyanmar-Regular.ttf>
"""
import glob
import os
import re
import sys

from fontTools.subset import Options, Subsetter
from fontTools.ttLib import TTFont, TTCollection


def cjk_text(wpt):
    chars = set()
    for path in glob.glob(os.path.join(wpt, "css", "css-text", "**", "*"), recursive=True):
        if not path.endswith((".html", ".xht", ".xhtml", ".css")) or not os.path.isfile(path):
            continue
        text = open(path, encoding="utf-8", errors="ignore").read()
        text = re.sub(r"&#x([0-9a-fA-F]+);", lambda m: chr(int(m.group(1), 16)), text)
        chars.update(c for c in text if 0x2E80 <= ord(c) <= 0x9FFF or 0xF900 <= ord(c) <= 0xFAFF or 0xFF00 <= ord(c) <= 0xFFEF)
    return chars


def ranges(*spans):
    return {c for lo, hi in spans for c in range(lo, hi + 1)}


def subset(font, unicodes, out):
    options = Options()
    options.name_IDs = ["*"]
    options.glyph_names = True
    options.layout_features = ["*"]
    options.notdef_outline = True
    options.recalc_bounds = True
    subsetter = Subsetter(options=options)
    subsetter.populate(unicodes=unicodes)
    subsetter.subset(font)
    font.save(out)
    print(f"wrote {out} ({os.path.getsize(out)} bytes)")


def main(wpt, cjk, khmer, thai, latin, myanmar):
    here = os.path.dirname(os.path.abspath(__file__))
    collection = TTCollection(cjk)
    jp = next(f for f in collection.fonts if "Noto Sans CJK JP" in f["name"].getDebugName(4) or f["name"].getDebugName(1) == "Noto Sans CJK JP")
    base = ranges((0x20, 0x7E), (0x3000, 0x303F), (0x3041, 0x3096), (0x309B, 0x309F), (0x30A0, 0x30FF), (0x31F0, 0x31FF))
    subset(jp, base | {ord(c) for c in cjk_text(wpt)}, os.path.join(here, "NotoSansCJKWptSubset.ttf"))
    subset(TTFont(khmer), ranges((0x20, 0x7E), (0x1780, 0x17FF), (0x19E0, 0x19FF)), os.path.join(here, "NotoSansKhmerWptSubset.ttf"))
    subset(TTFont(thai), ranges((0x20, 0x7E), (0xE00, 0xE7F)), os.path.join(here, "NotoSansThaiWptSubset.ttf"))
    subset(TTFont(latin), ranges((0x20, 0x7E), (0xA0, 0x2AF), (0x300, 0x36F), (0x370, 0x52F), (0x1E00, 0x1FFF), (0x2000, 0x206F), (0x20A0, 0x20CF), (0x2100, 0x214F)),
           os.path.join(here, "NotoSansWptSubset.ttf"))
    subset(TTFont(myanmar), ranges((0x20, 0x7E), (0x1000, 0x109F), (0xA9E0, 0xA9FF), (0xAA60, 0xAA7F)), os.path.join(here, "NotoSansMyanmarWptSubset.ttf"))


if __name__ == "__main__":
    if len(sys.argv) != 7:
        print(__doc__)
        sys.exit(1)
    main(*sys.argv[1:])
