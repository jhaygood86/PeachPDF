---
layout: default
---

# License

Usage of PeachPDF is **free and open source** under the terms of the **BSD 3-Clause license**. There is no cost, no royalty, and no separate commercial license — the same terms apply to everyone, whether or not you have a [paid support plan](support.md) or [sponsor the project](sponsorship.md).

## License text

```
Copyright (c) 2009, José Manuel Menéndez Poo
Copyright (c) 2013, Arthur Teplitzki
Copyright (c) 2017-2026 Justin Haygood

All rights reserved.

Redistribution and use in source and binary forms, with or without modification,
are permitted provided that the following conditions are met:

  Redistributions of source code must retain the above copyright notice, this
  list of conditions and the following disclaimer.

  Redistributions in binary form must reproduce the above copyright notice, this
  list of conditions and the following disclaimer in the documentation and/or
  other materials provided with the distribution.

  Neither the name of the menendezpoo.com, ArthurHub nor the names of its
  contributors may be used to endorse or promote products derived from
  this software without specific prior written permission.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS" AND
ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR CONTRIBUTORS BE LIABLE FOR
ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
(INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON
ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
(INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
```

## Third-party components

Portions of PeachPDF are sourced from third parties and are licensed under alternative, BSD-compatible permissive license terms:

The font and text engine is published as its own NuGet package, [`PeachDrawing.Text`](https://www.nuget.org/packages/PeachDrawing.Text), which PeachPDF depends on and which carries its own license notices (`LICENSE` and `THIRD-PARTY-LICENSES.md` inside the package). The PDFsharp-derived font readers, the FreeType port and the HarfBuzz ports live in that package; the Unicode data tables, the hyphenation pattern data and the dictionary word lists below live in `PeachDrawing.Text`'s own dependency, [`PeachDrawing.Text.Data`](https://www.nuget.org/packages/PeachDrawing.Text.Data) (installed automatically alongside it), which carries its own `LICENSE` and `THIRD-PARTY-LICENSES.md` in turn.

Portions of this software are copyright © 1996-2026 The FreeType Project (https://freetype.org). All rights reserved. This software is based in part on the work of the FreeType Team. The PeachPDF package carries the notices for the rest.

| Functionality | Origin | License |
|---|---|---|
| CSS engine (parsing, CSS-OM) | Fork of [ExCSS](https://github.com/TylerBrinks/ExCSS) (Tyler Brinks) | [MIT](https://github.com/jhaygood86/PeachPDF/blob/main/src/engine/PeachBrackets/CSS/license.txt) |
| PDF engine (document model, PDF writing) | Fork of [PDFsharp](https://github.com/empira/PDFsharp) (empira Software GmbH) | [MIT](https://github.com/jhaygood86/PeachPDF/blob/main/src/drawing/PeachDrawing.PDF/Engine/LICENSE.md) |
| Core HTML rendering engine lineage | Derived from [HtmlRenderer](https://github.com/ArthurHub/HTML-Renderer) (José Manuel Menéndez Poo, Arthur Teplitzki) | BSD 3-Clause (the license above) |
| Hyphenation pattern data (`hyphens: auto`) | CTAN's [hyph-utf8](https://ctan.org/pkg/hyph-utf8) package | A mix of permissive licenses including MIT and LPPL, plus BSD-style and public-domain patterns. Pattern files under copyleft (GPL/LGPL) or missing license terms are deliberately **not** shipped — see [`hyphens: auto` language coverage](html-css-support.md#hyphens-auto-language-coverage) |
| Text-processing data tables (Bidi_Class/bracket pairs/mirroring for the Unicode Bidi Algorithm; Vertical_Orientation; Script; Joining_Type for Arabic-family complex-script joining; Indic_Syllabic_Category/Indic_Positional_Category for the Indic and Universal Shaping Engine shapers, and for Khmer's own separate coeng/subjoined-consonant shaping) | The [Unicode Character Database](https://www.unicode.org/ucd/), version 18.0.0 | [Unicode License v3](https://www.unicode.org/license.txt), reproduced in [`PeachDrawing.Text.Data`'s THIRD-PARTY-LICENSES.md](https://github.com/jhaygood86/PeachPDF/blob/main/src/drawing/PeachDrawing.Text.Data/THIRD-PARTY-LICENSES.md) |
| Word lists for breaking lines in Thai, Lao, Khmer and Burmese, which write no spaces between words | The break-iterator dictionaries of [ICU](https://github.com/unicode-org/icu) (`thaidict.txt`, `laodict.txt`, `khmerdict.txt`, `burmesedict.txt`, release 78.3), reduced to sorted word lists | Thai and Khmer: [Unicode License v3](https://www.unicode.org/license.txt); Lao and Burmese: BSD-style notices of their own authors — all reproduced in [`PeachDrawing.Text.Data`'s THIRD-PARTY-LICENSES.md](https://github.com/jhaygood86/PeachPDF/blob/main/src/drawing/PeachDrawing.Text.Data/THIRD-PARTY-LICENSES.md) |
| TrueType bytecode interpreter and glyph loader, and the loader of CFF fonts, used to grid-fit (hint) glyph outlines for the raster backend | Ported to C# from [FreeType](https://freetype.org) 2.14.3 (`ttinterp.c`, `ttobjs.c`, `ttgload.c`, `ttpload.c`, `ttgxvar.c`, `ftcalc.c`, `cffparse.c`, `cffload.c`, `cffgload.c`) by David Turner, Robert Wilhelm and Werner Lemberg; the auto-hinter and rasterizers are not used | The [FreeType Project License](https://github.com/jhaygood86/PeachPDF/blob/main/src/drawing/PeachDrawing.Text/Internal/Hinting/FreeType/FTL.TXT) (a permissive BSD-style license with a credit clause; FreeType is dual-licensed and this project uses the FTL option) — see [THIRD-PARTY-LICENSES.md](https://github.com/jhaygood86/PeachPDF/blob/main/src/drawing/PeachDrawing.Text/THIRD-PARTY-LICENSES.md) and the [porting notes](https://github.com/jhaygood86/PeachPDF/blob/main/src/drawing/PeachDrawing.Text/Internal/Hinting/FreeType/PORTING-NOTES.md) |
| Adobe's CFF engine (stem and blue-zone hinting of CFF outlines) | Ported to C# from the `psaux` module of [FreeType](https://freetype.org) 2.14.3, contributed to it by Adobe Systems Incorporated; only the parts for CFF and CFF2 (variable CFF) fonts, not Type 1 | The FreeType Project License with Adobe's additional patent license grant (each contributor grants a royalty-free license to the patent claims its contribution necessarily infringes, ending for a licensee who sues over the work) — see [THIRD-PARTY-LICENSES.md](https://github.com/jhaygood86/PeachPDF/blob/main/src/drawing/PeachDrawing.Text/THIRD-PARTY-LICENSES.md) |
| Arabic/Syriac cursive-joining state machine | Ported from [HarfBuzz](https://github.com/harfbuzz/harfbuzz)'s `hb-ot-shaper-arabic.cc` | HarfBuzz's "Old MIT" license (functionally MIT-equivalent) — see [THIRD-PARTY-LICENSES.md](https://github.com/jhaygood86/PeachPDF/blob/main/THIRD-PARTY-LICENSES.md) |
| GPOS cursive attachment positioning formula | Ported from [HarfBuzz](https://github.com/harfbuzz/harfbuzz)'s `OT/Layout/GPOS/CursivePosFormat1.hh` | HarfBuzz's "Old MIT" license (functionally MIT-equivalent) — see [THIRD-PARTY-LICENSES.md](https://github.com/jhaygood86/PeachPDF/blob/main/THIRD-PARTY-LICENSES.md) |
| Indic shaper (the nine Indic scripts): syllable grammar, reordering, character classes, feature staging, vowel constraints and shaper selection | Ported from [HarfBuzz](https://github.com/harfbuzz/harfbuzz)'s `hb-ot-shaper-indic-machine.rl`, `hb-ot-shaper-indic.cc`, `hb-ot-shaper-vowel-constraints.cc` and `gen-indic-table.py` | HarfBuzz's "Old MIT" license (functionally MIT-equivalent) — see [THIRD-PARTY-LICENSES.md](https://github.com/jhaygood86/PeachPDF/blob/main/THIRD-PARTY-LICENSES.md) |
| Universal Shaping Engine syllable grammar/reorder/category-derivation algorithm | Ported from [HarfBuzz](https://github.com/harfbuzz/harfbuzz)'s `hb-ot-shaper-use-machine.rl`, `hb-ot-shaper-use.cc`, and `gen-use-table.py` | HarfBuzz's "Old MIT" license (functionally MIT-equivalent) — see [THIRD-PARTY-LICENSES.md](https://github.com/jhaygood86/PeachPDF/blob/main/THIRD-PARTY-LICENSES.md) |
| Khmer coeng/subjoined-consonant shaping syllable grammar/reorder/category-derivation algorithm (HarfBuzz's own separate, pre-Universal-Shaping-Engine "Indic" shaper) | Ported from [HarfBuzz](https://github.com/harfbuzz/harfbuzz)'s `hb-ot-shaper-khmer-machine.rl`, `hb-ot-shaper-khmer.cc`, and `gen-indic-table.py` | HarfBuzz's "Old MIT" license (functionally MIT-equivalent) — see [THIRD-PARTY-LICENSES.md](https://github.com/jhaygood86/PeachPDF/blob/main/THIRD-PARTY-LICENSES.md) |
| `feTurbulence` Perlin noise (SVG and CSS filters in the raster backend) | Transliterated to C# from the reference implementation in the W3C [Filter Effects Module Level 1](https://www.w3.org/TR/filter-effects-1/) | Copyright © 2018 W3C® (MIT, ERCIM, Keio, Beihang), used under the W3C permissive document license — see [THIRD-PARTY-LICENSES.md](https://github.com/jhaygood86/PeachPDF/blob/main/src/drawing/PeachDrawing/THIRD-PARTY-LICENSES.md) |
| WOFF2 glyph-table reconstruction (triplet decoding, bounding-box bitmap, instruction stream) | Follows [fontTools](https://github.com/fonttools/fonttools)'s `Lib/fontTools/ttLib/woff2.py` (`WOFF2GlyfTable`) | MIT (Copyright © 2017 Just van Rossum) — see [THIRD-PARTY-LICENSES.md](https://github.com/jhaygood86/PeachPDF/blob/main/src/drawing/PeachDrawing.Text/THIRD-PARTY-LICENSES.md) |
| Barcode encoders (QR code, Data Matrix, Code 128 and GS1-128, EAN-13, EAN-8, UPC-A) | Ported from [FreePDF](https://github.com/io7/FreePDF) (`PdfSharp.BarCodes`), written there from ISO/IEC 18004, 16022, 15417 and 15420 and the GS1 General Specifications | MIT (Copyright © 2001-2026 empira Software GmbH) — see [THIRD-PARTY-LICENSES.md](https://github.com/jhaygood86/PeachPDF/blob/main/src/drawing/PeachDrawing.Core/THIRD-PARTY-LICENSES.md) |

### Font assets

Every font the repository bundles lives in one place — the `assets/fonts/` directory — shared by the test suite, the showcase harness and the browser demo, with each font's original license notice kept intact beside it in an accompanying `.LICENSE.txt`.

**None of these fonts is shipped in the PeachPDF library or its NuGet package**, and none imposes any obligation on applications that consume PeachPDF. They exist so the test suite can exercise font matching, `unicode-range` selection, subsetting/embedding, monochrome-emoji (astral / `cmap` format-12) and color-glyph (`COLR`/`CPAL`) rendering against real font files instead of depending on whatever happens to be installed on the machine running the tests; so the showcase can demonstrate color fonts; and — for the Liberation family only — so the [in-browser demo](getting-started.md) has fonts at all, since a WebAssembly host has no discoverable system fonts. The Liberation fonts are the one exception to "not distributed": they are served as static assets by the demo page.

| Font | Used by | License |
|---|---|---|
| Liberation Sans, Liberation Serif, Liberation Mono 2.1.5 (© 2012 Red Hat, Inc.) — see `assets/fonts/LiberationFonts.LICENSE.txt` | Browser demo, showcase | [SIL OFL 1.1](https://openfontlicense.org/) |
| Noto Emoji (subset; © 2013 Google LLC) — see `assets/fonts/NotoEmoji-Regular.LICENSE.txt` | Tests | [SIL OFL 1.1](https://openfontlicense.org/) |
| Noto Color Emoji (COLR v1 subset; © 2013 Google LLC) — the real color-emoji font in the [Color Fonts showcase](showcase.html); see `assets/fonts/NotoColorEmoji-Subset.LICENSE.txt` | Tests, showcase | [SIL OFL 1.1](https://openfontlicense.org/) |
| Noto Color Emoji (COLR v1 sequence subset; © 2013 Google LLC) — the emoji-sequence row of the [Color Fonts showcase](showcase.html), retaining the font's `ccmp` feature; see `assets/fonts/NotoColorEmojiSequences-Subset.LICENSE.txt` | Showcase | [SIL OFL 1.1](https://openfontlicense.org/) |
| Nabla (COLR v1 subset; © 2022 The Nabla Project Authors) — the 7-palette color font behind `font-palette` support and the [font-palette showcase](showcase.html); see `assets/fonts/NablaSubset.LICENSE.txt` | Tests, showcase | [SIL OFL 1.1](https://openfontlicense.org/) |
| Recursive (Mono Casual Static subset; © 2020 The Recursive Project Authors) — a real font with genuine numbered stylistic-set (`ss01`/`ss02`) GSUB data, behind the `font-variant-alternates`/`@font-feature-values` [showcase](showcase.html); see `assets/fonts/RecursiveSubset.LICENSE.txt` | Tests, showcase | [SIL OFL 1.1](https://openfontlicense.org/) |
| Noto Sans Hebrew (subset; © The Noto Project Authors) — real Hebrew glyphs for the [bidirectional text showcase](showcase.html); see `assets/fonts/NotoSansHebrewSubset.LICENSE.txt` | Tests, showcase | [SIL OFL 1.1](https://openfontlicense.org/) |
| Noto Sans Arabic (subset; © 2022 The Noto Project Authors) — real Arabic glyphs for the [Arabic-family joining showcase](showcase.html); see `assets/fonts/NotoSansArabicSubset.LICENSE.txt` | Tests, showcase | [SIL OFL 1.1](https://openfontlicense.org/) |
| Aref Ruqaa (subset; © 2022 The Noto Project Authors) — a calligraphic Arabic font whose own joining relies on GPOS cursive attachment, for the same showcase; see `assets/fonts/ArefRuqaaSubset.LICENSE.txt` | Tests, showcase | [SIL OFL 1.1](https://openfontlicense.org/) |
| Noto Sans Devanagari (subset; © 2022 The Noto Project Authors) — real Devanagari glyphs for the [Devanagari USE showcase](showcase.html); see `assets/fonts/NotoSansDevanagariSubset.LICENSE.txt` | Tests, showcase | [SIL OFL 1.1](https://openfontlicense.org/) |
| Noto Sans Bengali (subset; © 2022 The Noto Project Authors) — real Bengali glyphs for the [USE: Bengali, Gujarati & Tamil showcase](showcase.html); see `assets/fonts/NotoSansBengaliSubset.LICENSE.txt` | Tests, showcase | [SIL OFL 1.1](https://openfontlicense.org/) |
| Noto Sans Gujarati (subset; © 2022 The Noto Project Authors) — real Gujarati glyphs for the same showcase; see `assets/fonts/NotoSansGujaratiSubset.LICENSE.txt` | Tests, showcase | [SIL OFL 1.1](https://openfontlicense.org/) |
| Noto Sans Tamil (subset; © 2022 The Noto Project Authors) — real Tamil glyphs for the same showcase; see `assets/fonts/NotoSansTamilSubset.LICENSE.txt` | Tests, showcase | [SIL OFL 1.1](https://openfontlicense.org/) |
| Noto Sans Thai (subset; © 2022 The Noto Project Authors) — real Thai glyphs for the dictionary line breaking showcase; see `assets/fonts/NotoSansThaiSubset.LICENSE.txt` | Tests, showcase | [SIL OFL 1.1](https://openfontlicense.org/) |
| Noto Sans Lao (subset; © 2022 The Noto Project Authors) — real Lao glyphs for the same showcase; see `assets/fonts/NotoSansLaoSubset.LICENSE.txt` | Showcase | [SIL OFL 1.1](https://openfontlicense.org/) |
| Noto Sans Khmer (subset; © 2022 The Noto Project Authors) — real Khmer glyphs, including real coeng/subjoined-consonant shaping, for the same showcase and for tests; see `assets/fonts/NotoSansKhmerSubset.LICENSE.txt` | Tests, showcase | [SIL OFL 1.1](https://openfontlicense.org/) |
| Inter | Tests | [SIL OFL 1.1](https://openfontlicense.org/) |
| Source Code Pro | Tests | [SIL OFL 1.1](https://openfontlicense.org/) |
| Source Sans 3 | Tests | [SIL OFL 1.1](https://openfontlicense.org/) |
| gsubtest-lookup3 (synthetic GSUB conformance font; © web-platform-tests contributors) — the only publicly available font found with real petite-caps/all-petite-caps GSUB Alternate Substitution data; see `assets/fonts/gsubtest-lookup3.LICENSE.txt` | Tests | [3-Clause BSD](https://github.com/web-platform-tests/wpt/blob/master/LICENSE.md) |

The two hand-authored `COLR` color-glyph fixtures used by the color-font tests (`ColorTestV0.ttf` / `ColorTestV1.ttf`) contain no third-party font data and are released into the public domain (CC0); see `assets/fonts/ColorTestFonts.LICENSE.txt`. The same applies to `CcmpLigatureTest.ttf`, the hand-authored fixture behind the `GSUB` `ccmp` and default-ignorable tests; see `assets/fonts/CcmpLigatureTest.LICENSE.txt`. `LineBreakTest.ttf`, the hand-authored font of one-em squares behind the line breaking tests and the `line-break` showcase, is likewise public domain; see `assets/fonts/LineBreakTest.LICENSE.txt`.

**A note on the Liberation WOFF files.** The bundled Liberation fonts are format-converted from the upstream TrueType release ([liberation-fonts 2.1.5](https://github.com/liberationfonts/liberation-fonts)) to WOFF 1.0, which roughly halves the demo's download. The Liberation license declares a Reserved Font Name, and the OFL's definition of a "Modified Version" includes changing formats — so under [the SIL OFL FAQ](https://openfontlicense.org/documents/OFL-FAQ.txt) §2.2.1 the name may only be retained when the original font data is unchanged apart from WOFF compression and no conflicting WOFF metadata is added. The conversion satisfies both conditions: it is a lossless recompression with no subsetting and no WOFF metadata block, and it is verified after the fact — outlines, metrics, character mapping and the copyright/license name records are all compared against the source. The script that performs and checks it is `assets/fonts/convert_liberation_webfonts.py`, which also explains why the format is WOFF 1.0 rather than the smaller WOFF2.

### Showcase assets (not distributed)

The following non-font assets are embedded in the `PeachPDF.TestHarness` project **solely to render a showcase** — they are **not shipped in the PeachPDF library or its NuGet package**, and impose no obligation on applications that consume PeachPDF. Each original license notice is kept intact in the file header and/or an accompanying `LICENSE.txt`:

| Asset | License |
|---|---|
| [Charts.css](https://chartscss.org) v1.2.0 (© 2020 Rami Yushuvaev) — the pure-CSS charting framework used by the [Charts.css showcase](showcase.html); see `src/harness/PeachPDF.TestHarness/charts.css.LICENSE.txt` | [MIT](https://github.com/jhaygood86/PeachPDF/blob/main/src/harness/PeachPDF.TestHarness/charts.css.LICENSE.txt) |

## License FAQ

### Can I use PeachPDF in a commercial product?

Yes. The BSD 3-Clause license permits commercial use with no fees or royalties. Closed-source, SaaS, internal tooling, shipped desktop software — all fine.

### Do I have to open-source my application?

No. BSD 3-Clause is a *permissive* license, not a copyleft one. Using, linking, or embedding PeachPDF places no requirements on your own code's license.

### What am I required to do?

If you redistribute PeachPDF's source code, keep the copyright notice, conditions, and disclaimer intact. If you redistribute it in binary form (which includes shipping an application that bundles it), reproduce the copyright notice, conditions, and disclaimer in your documentation and/or other distribution materials. Consuming the unmodified [NuGet package](https://www.nuget.org/packages/PeachPDF) already carries the project's license notices with it; most applications satisfy the binary-form requirement with an ordinary third-party-notices file or "about" screen entry.

The FreeType Project License adds one thing to that for an application that ships the font engine: its documentation has to state that the software is based in part on the work of the FreeType Team. The credit line at the top of [Third-party components](#third-party-components) is the text FreeType suggests for it, and can go in the same notices file or "about" screen. The `PeachDrawing.Text` package, the `peachpdf` release archives and the `--credits` output of the command-line tool all carry `FTL.TXT`.

### Can I modify PeachPDF or maintain my own fork?

Yes — modification and redistribution are explicitly permitted, under the same notice conditions above. Contributions back upstream are welcome but never required.

### Can I use the authors' names to promote my product?

No. The third clause forbids using the names of the copyright holders or contributors to endorse or promote derived products without prior written permission. Saying your product *uses* PeachPDF is fine; implying the authors *endorse* your product is not.

### Is there a warranty?

No — the software is provided "as is", without warranty of any kind, and the copyright holders are not liable for damages arising from its use. If you need guaranteed help, response times, or integration assistance, that's exactly what the [paid support plan](support.md#paid-support) is for.

### Does buying paid support or sponsoring change the license?

No. Support and [sponsorship](sponsorship.md) buy help and priority, not different license terms. Everyone uses PeachPDF under the same BSD 3-Clause license.
