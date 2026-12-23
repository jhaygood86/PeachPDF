# WPT `css-fonts` module (reftests and testharness) and the `font` shorthand's "/ initial"

`css-fonts` ran one file (floor 1). `modules.json` now takes all of `css/css-fonts` and `testharness-modules.json` has a `css-fonts` entry.
Baseline at the pinned commit (Linux, local fonts): reftests 223 pass of 348 runnable (217 skipped, all testharness.js tests); testharness
2287/5310 subtests before the fix, 3041/5310 after. Floors: 210 (`wpt-floors.json`), 2950 (`wpt-floors-dom.json`), seeded below the local counts for CI font differences.

**The bug:** serializing the `font` shorthand wrote `xx-large / initial simple` whenever line-height was not declared. `font`'s optional
line-height slot is `LineHeightConverter.StartsWithDelimiter().Option()`; `OptionValueConverter.Construct` drops a value whose text is the
`initial` sentinel, but `StartsWithValueConverter` had already prefixed it, so the text was `/ initial` and was kept. `OptionValueConverter`
(both variants) now treats `/ initial` as the sentinel too. One bug, about 700 subtests (`test_font_family_parsing.html` alone has 1,212 subtests).

**Found by running it:** `fetch` got HTTP 429 from codeload.github.com because it sent no User-Agent; it now sends `HostResourceLoader.UserAgent`.
On this machine several other modules sit under their floors (css-flexbox 506/604, css2-generated 205/239, css-text 893/933...) identically with and
without this change: the floors come from the CI runner's fonts.

**Not done:** `@font-feature-values` (`@styleset`/`@ornaments` rules, about 270 subtests), `palette-mix()` parsing (about 140), the scripting-tier floor for css-fonts (still 1, unmeasured).

## Follow-up: `@font-feature-values` and `palette-mix()` (same day)
Testharness 3041 -> 3368 of 5310 subtests (63%); reftests 224/348; scripting tier 236/388 (floor was 1, now 225).
- `CssRuleType` had no value for `@font-feature-values`, so `rule.type` was 0 for every rule (about 160 subtests): added `FontFeatureValues = 14` (CSSOM's legacy number; `PublicApi.txt` updated).
- The nested blocks serialize each declaration with a trailing `;`, drop declarations the registry would reject (same `ParseIntegerList`/`IsValidFeatureValueName`, now internal and shared, so what is shown is what registers; a negative integer is now invalid), and escape names (`\:blah`). Left: a name that is not an ident token (`?x`, `"x"`) is still kept, because the declaration parser accepts any name.
- `palette-mix()` followed the old Fonts 4 draft (exactly two operands, `in <space>` required). The tests follow the current one: one or more operands, optional method (default `in oklab`), nested `palette-mix()` operands, a percentage before or after the operand, canonical serialization (`PaletteMixGrammar.Serialize`: default method and `shorter` omitted, `xyz` -> `xyz-d65`, omitted percentages filled in, 50/50 and 100% left out). The resolver mixes N operands one after the other, each by its share against the sum so far. Both-0% is no longer invalid (the tests expect it valid).
- Not done: `calc()` percentages in `palette-mix()`; the spaces `a98-rgb`, `prophoto-rgb`, `rec2020`, `display-p3-linear` (the shared accepted gap of `ColorInterpolationMethodGrammar`).
- 86 engine tests fail on this machine with or without these changes (same names, checked by stashing): layout tests that depend on the local fonts.


## The runner no longer sees the machine's fonts

The floors used to differ between a local run and CI by tens of tests (css-text, css2-flow, css-flexbox...), and the cause was the fonts: the
generic families were pinned to the bundled Liberation faces, but anything they lack fell through to whatever the machine had (fontconfig on
Linux, the static tables in `FontResolver` elsewhere), and CI installed its own set (`fonts-dejavu-core`, `fonts-noto-*`) and a fontconfig pin.

- `new FontSet(includeInstalledFonts: false)` (public, `IncludesInstalledFonts`) stops `FontResolver` discovering system fonts;
  `RasterRenderContext(FontSet)` takes it; `FontDefaults.DefaultFamily` got a setter, because the default font was otherwise picked from the
  installed ones ("Cannot find font: Nimbus Sans" on every test is what a missing setter looks like).
- The runner (`WptRenderer.CreateContext`) uses it with Liberation behind every generic family, Ahem, STIX Two Math behind `math` (the
  `math` mapping must be added explicitly now: without it every stretchy operator, `mathml/.../op-dict-3/5/7`, fails) and the `Noto*.ttf`
  subsets of `assets/fonts` registered as fallbacks. `generate_wpt_fallback_subsets.py` makes the four new ones (CJK, Khmer, Thai, Myanmar,
  Latin) from the upstream fonts; the characters it keeps for CJK are read from the css-text tests, so a new test using a new Han character
  needs the script re-run.
- Measured against the CI run of the base commit: every reftest module is equal or higher (css-text +4), the scripting tier is equal or higher
  (css-text lost one Burmese test until the Myanmar subset was added), and the testharness tier matches (css-fonts 3368/5310).
  `html-tabular` read 18 once against a floor of 20 and 20 on a re-run: it is a timeout on a loaded machine, not a font.
- `wpt.yml` no longer installs fonts or pins fontconfig: the step did nothing once the machine's fonts are out of sight.
- The first, wrong, comparison was against a CI run of a newer commit (five commits ahead of the branch), which made features I did not have
  look like font losses: compare against a run whose head is an ancestor of the branch.
