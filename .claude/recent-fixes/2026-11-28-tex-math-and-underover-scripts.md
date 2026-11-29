# LaTeX math (opt-in) and under/over script placement

**What landed.** `HtmlDocumentOptions.EnableTexMath` (`PdfGenerateConfig.EnableTexMath`, CLI `--tex-math`) turns `\(..\)`, `\[..\]`, `$$..$$`, `$..$` and `span`/`div.math` into MathML before the cascade (`Html/Core/Parse/TexMathRewriter.cs`, converter in `MathML/Tex/`). Each formula keeps its source in an `application/x-tex` annotation. Off by default: a `$` in ordinary prose must never become math unasked.

**Traps found by rendering.**
- `$5 or $z$` mis-paired. A `$` opens only before a non-space that is not a price; it closes only after a non-space and before a non-digit.
- A function name followed by U+2061 drew tofu in fonts without the glyph, and wrapped wrongly inside `munder`. The converter now emits a thin `mspace` and wraps atom + suffix in an `mrow` so limits attach to the whole function.
- `LayoutUnderOver` placed an ordinary (non-large-operator) base's under/over script without the script's own ascent/descent, so `\lim_{n\to\infty}` overlapped. The under script now sits `underbar gap + underBox.Ascent` below the base and the over script `overbar gap + overBox.Descent` above it. Large operators have their own path and were already right.

**Evidence.** PeachBrackets.Tests 1533, Engine.Tests 20639, Scripting.Tests 327 green; WPT mathml reftests 147, scripting 275, testharness 3516/3726 (floors met); the `tex_math` showcase and a munder probe rendered and inspected.

**Not done.** Macros (`\newcommand`), packages and most of LaTeX beyond the documented subset; unknown commands render as `<merror>`.
