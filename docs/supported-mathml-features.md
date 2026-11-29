# Supported MathML Features

PeachPDF renders inline `<math>` elements — MathML embedded directly in HTML markup — as real vector
PDF content: glyphs are drawn through the same text pipeline as ordinary HTML text, fraction bars and
radical rules are native PDF path/fill operators, and stretchy operators (parentheses, brackets, radical
signs, ...) are built from the font's own [OpenType `MATH` table](https://learn.microsoft.com/en-us/typography/opentype/spec/math)
glyph data. Nothing is rasterized to a bitmap.

The layout algorithm targets [MathML Core](https://w3c.github.io/mathml-core/) — the W3C/browser-vendor
specification that gives MathML 3's presentation markup a fully concrete box model and layout algorithm
(the parent [MathML 3](https://www.w3.org/TR/MathML3/) specification leaves layout details
implementation-defined). This page documents exactly what is and is not supported; where a feature is
only partially supported, the specific gaps are noted.

A `<math>` element needs a font with a real `MATH` table to render structurally correct fraction bars,
radicals, script sizing, and stretchy operators — see [Fonts](../README.md#fonts) for how PeachPDF
resolves fonts, and [Fallback when no `MATH` table is present](#fallback-when-no-math-table-is-present)
below for what happens without one.

---

## CSS Selector Matching

MathML is XML, so selectors match MathML element types, attribute names/values, classes, and IDs
**case-sensitively** ([Selectors 4 §6](https://www.w3.org/TR/selectors-4/#casesens)) — e.g. `MI {}` does
not match `<mi>`. This is the same rule [SVG](supported-svg-features.md#css-integration) follows, and it
holds even for an attribute name that would otherwise be on the HTML Standard's fixed
[case-insensitive legacy-attribute list](html-css-support.md#attribute-selectors) (`type`, `dir`, `align`,
...) — that exception is scoped to elements in the HTML namespace only, so it never applies inside `<math>`.

## Root Element

| Element | MDN Reference | Notes |
|---------|---------------|-------|
| `math` | [math](https://developer.mozilla.org/en-US/docs/Web/MathML/Reference/Element/math) | The `display` attribute (`"block"`/`"inline"`, MathML Core §2.1) sets the formula's initial `displaystyle`. In display style a fraction keeps its numerator and denominator at full size and uses the font's display-style shifts and gaps, a large operator (`largeop`, such as a summation) takes the tall display variant of its glyph, and the limits of an operator are set above and below it; outside display style the limits of an operator with `movablelimits` are set as scripts. It does not change the CSS box-level `display` of the element itself; a `<math>` element always participates in ordinary HTML inline flow, the same way an inline `<svg>` does. Genuine CSS properties — `color`, `font-family`, `font-size`, `background` — cascade into `<math>` content normally, from the surrounding document. The user-agent stylesheet gives `<math>` `font-family: math` (per MathML Core), so a formula is typeset in the first installed math font (see [generic families](usage-examples.md#generic-families-and-system-ui)) unless the author sets a `font-family`. An explicit CSS `width`/`height` (including a percentage, resolved against the containing block) resizes the element's own box independently of its content — per MathML Core, `<math>` is not a replaced element the way `<img>`/`<svg>` are, so the formula's internal typesetting is never rescaled to fit; content can overflow a box smaller than its natural size, or leave extra space in a larger one, exactly like an ordinary block whose content doesn't fill its author-specified size. A formula whose box is a block (`display="block"`, or `display: block` in CSS) is centered in it when it fits and, when it does not, held to the start edge (the left; the right, with the formula overflowing to the left, under `direction: rtl`) so that all of it can be reached by scrolling; its `overflow` clips what is in it to its padding box |

## Token Elements

| Element | MDN Reference | Notes |
|---------|---------------|-------|
| `mi` | [mi](https://developer.mozilla.org/en-US/docs/Web/MathML/Reference/Element/mi) | Identifier text, drawn via the ordinary text pipeline |
| `mn` | [mn](https://developer.mozilla.org/en-US/docs/Web/MathML/Reference/Element/mn) | Numeric literal text |
| `mo` | [mo](https://developer.mozilla.org/en-US/docs/Web/MathML/Reference/Element/mo) | Operator/fence/separator text. `form` (`prefix`/`infix`/`postfix`), `stretchy`, `fence`, `separator`, `lspace`/`rspace`, `minsize`/`maxsize` are read when the author sets them explicitly. Any of `form`/`stretchy`/`symmetric`/`largeop`/`movablelimits`/`lspace`/`rspace` the author leaves unset falls back to MathML Core's own [operator dictionary](#operator-dictionary) (Appendix B) default for that character, rather than a flat approximation — e.g. a bare `<mo>(</mo>` stretches by default with no explicit `stretchy`/`fence` attribute needed. `accent`, when an `mo` is an under or over script, says whether it is an accent; without it the common accent characters (the diaeresis, macron, acute, caron, breve, dot, ring, tilde and the combining marks) are accents (see [Script and Limit Schemata](#script-and-limit-schemata)'s `munder`/`mover`/`munderover` row). An operator's spacing belongs to the *embellished operator* it is the core of (an `mo`, or a script, fraction, row or padded element built on one) and is applied around the whole of it; its `form` follows from where that sits among its parent's non-space-like children. A stretchy one-character operator stretches along the block axis to the ink of the other children of its row, centered on the math axis when symmetric and held between `minsize` and `maxsize`; it does not stretch along the inline axis (arrows and braces over or under a base) yet |
| `mtext` | [mtext](https://developer.mozilla.org/en-US/docs/Web/MathML/Reference/Element/mtext) | Plain text, not italicized by default (per spec) |
| `ms` | [ms](https://developer.mozilla.org/en-US/docs/Web/MathML/Reference/Element/ms) | String literal text |
| `mspace` | [mspace](https://developer.mozilla.org/en-US/docs/Web/MathML/Reference/Element/mspace) | `width`/`height`/`depth` — full MathML length grammar, including the named space keywords (`thinmathspace` … `veryverythickmathspace`, and their `negative...` variants) and the [font-relative units](html-css-support.md#font-relative-units) (`em`/`ex`/`ch`/`cap`/`ic`/`lh`, and `rem`/`rex`/`rch`/`rcap`/`ric`/`rlh` against the HTML root element's font), measured from the formula's math font at the element's own (script-level-scaled) size |
| `mathvariant` | [mathvariant](https://developer.mozilla.org/en-US/docs/Web/MathML/Reference/Global_attributes/mathvariant) | A single-character `mi` is automatically italicized by substituting its Unicode "math italic" codepoint (MathML Core §4.2's `text-transform: math-auto`, Appendix C.1) — e.g. a lone variable `x` renders as the slanted 𝑥, while a multi-character identifier like `exp` does not. `mathvariant="normal"` cancels this. No other `mathvariant` value has any effect, which matches MathML Core itself: it defines no bold/italic/double-struck/etc. mapping at all, and instead expects authors to use the corresponding Unicode Mathematical Alphanumeric Symbols characters directly |

### HTML inside a token

A token (`mi`, `mo`, `mn`, `ms`, `mtext`) may hold HTML elements as well as text, which is how a formula puts a label, a link or a small box in the middle of it. What the token holds is HTML, parsed and styled as any HTML is (only `mglyph` and `malignmark` stay MathML), and the box layout sets it as the content of a block: its children are blockified, as the items of a flex container are, and the block is as wide as its content wants to be, a line of text as wide as the line, an `inline-block` as wide as its `width`. The formula then treats the token as one box of that size, on the baseline of the first line of its content, so the token's own margin, border, padding and `width` apply as they do for any element of a formula and an absolutely positioned token is placed by its offsets. The content is drawn where the formula puts that box. A token whose HTML is only its own text (inline elements that add nothing: no box, no other font or color, no decoration) is the token's text, set as one run and as tall as the ink of that text; a token that holds an `inline-block`, an image or a block is as tall as the line of that content.

Text beside an element in a token is laid out with it (the element is a block, so the text on either side is in an anonymous block each). An `mo` that holds elements has the default operator properties (spacing of 5/18 em either side, not stretchy), not the dictionary entry for its text.

An element of a formula that an author gives a display of CSS's own (`block`, `inline-block`, `flex`, `grid`, `flow-root`) is laid out as a box, with what is in it set as ordinary content: floats in it float and are drawn, whole. The user agent's `float: none` stays for every other element (a MathML element has a math display, for which a float computes to `none`).

The children of a `semantics` or a `maction` after the first are not displayed (the user agent's `display` for them is `none`, MathML Core's user agent sheet; the `actiontype` and `selection` attributes change nothing), and the formula lays out the children that are displayed, as an `mrow` does: an author's `display` shows another child (`display: math`, or `inline` for an `annotation`, whose content is then set as boxes in the way above) or hides the first. `display: math` is the value that gives a MathML element its own layout back.

Limits: the HTML in a token is not selectable or hit-testable as part of the formula, and its links are not recorded as the document's links; an element in the token that has its own MathML meaning (an `mspace` in an `mtext`) is an HTML element there, as the HTML Standard parses it.

## General Layout Schemata

| Element | MDN Reference | Notes |
|---------|---------------|-------|
| `mrow` | [mrow](https://developer.mozilla.org/en-US/docs/Web/MathML/Reference/Element/mrow) | Horizontal concatenation of its children. Inter-element spacing around an `mo` with no explicit `lspace`/`rspace` comes from the full [operator dictionary](#operator-dictionary) (MathML Core Appendix B) |
| `mfrac` | [mfrac](https://developer.mozilla.org/en-US/docs/Web/MathML/Reference/Element/mfrac) | Numerator/denominator stacked around a real, measured fraction rule, using the font's own `MATH` table constants (`FractionRuleThickness`, `FractionNumeratorGapMin`/`DenominatorGapMin`, `AxisHeight`). `linethickness` override is supported. `bevelled="true"` is parsed but renders as an ordinary (non-slanted) fraction — an accepted gap |
| `msqrt` / `mroot` | [msqrt](https://developer.mozilla.org/en-US/docs/Web/MathML/Reference/Element/msqrt) / [mroot](https://developer.mozilla.org/en-US/docs/Web/MathML/Reference/Element/mroot) | A real, measured vinculum (radical rule) over the radicand, plus the radical sign itself drawn from the font's `MATH` table `MathVariants` vertical constructions (stretched to match the radicand's height) when the font provides one, reserving that chosen glyph's own real advance width (from the font's `hmtx` table) rather than an approximation. Falls back to a fixed fraction of the current font size only when the font has no `MATH` table or no vertical construction for the radical sign at all. `mroot`'s index is positioned and sized per MathML Core (two script levels smaller, kerned before/after) |
| `mstyle` | [mstyle](https://developer.mozilla.org/en-US/docs/Web/MathML/Reference/Element/mstyle) | `displaystyle`, `scriptlevel`, `mathsize`, `mathcolor` are honored for the subtree (`displaystyle` is cascaded but the layout does not yet read it, so it changes no sizing), and so are the CSS [`math-style`](#css-properties-of-math) and `math-depth`; `mathbackground` and the deprecated MathML 2 presentation attributes it also accepted are not rendered |
| `mspace` | (see Token Elements above) | |
| `mphantom` | [mphantom](https://developer.mozilla.org/en-US/docs/Web/MathML/Reference/Element/mphantom) | Reserves its content's exact size; draws nothing |
| `mpadded` | [mpadded](https://developer.mozilla.org/en-US/docs/Web/MathML/Reference/Element/mpadded) | `width`/`height`/`depth`/`lspace`/`voffset` (each a plain CSS `<length-percentage>`, including the [font-relative units](html-css-support.md#font-relative-units) — a percentage value falls back to that attribute's own default, per spec) override the box's reported size and reposition its content within it, without rescaling the content itself. `height`/`depth` both default to the content's own natural *ascent* when absent (MathML Core's own default, not a bug) |
| `mfenced` | [mfenced](https://developer.mozilla.org/en-US/docs/Web/MathML/Reference/Element/mfenced) *(removed from MathML Core; not supported here)* | Not given fences or separators: it lays out as a plain `mrow` of its children, as in Chromium and Firefox (which dropped it in version 73). Write the `mo` fences and separators out, or use `mrow` |
| `menclose` | [menclose](https://developer.mozilla.org/en-US/docs/Web/MathML/Reference/Element/menclose) *(not in MathML Core; supported here for MathML 3 compatibility)* | Parsed (including the `notation` attribute), but renders as a plain pass-through of its content — no enclosure mark is drawn. An accepted gap |
| `merror` | [merror](https://developer.mozilla.org/en-US/docs/Web/MathML/Reference/Element/merror) | Renders its content plainly, like an `mrow` — MathML Core drops the "highlight as a syntax error" presentational suggestion |

## Script and Limit Schemata

| Element | MDN Reference | Notes |
|---------|---------------|-------|
| `msub` / `msup` / `msubsup` | [msub](https://developer.mozilla.org/en-US/docs/Web/MathML/Reference/Element/msub) / [msup](https://developer.mozilla.org/en-US/docs/Web/MathML/Reference/Element/msup) / [msubsup](https://developer.mozilla.org/en-US/docs/Web/MathML/Reference/Element/msubsup) | Shift-up/shift-down and script-size scaling (`ScriptPercentScaleDown`) come from the font's `MATH` table constants, with a minimum-clearance check between a simultaneous sub- and superscript (`SubSuperscriptGapMin`). Per-glyph corner kerning (`MathKernInfo`) is not applied — an accepted gap; scripts are still correctly shifted and sized, just without the extra fine-grained horizontal kerning a `MathKernInfo`-aware engine would add |
| `munder` / `mover` / `munderover` | [munder](https://developer.mozilla.org/en-US/docs/Web/MathML/Reference/Element/munder) / [mover](https://developer.mozilla.org/en-US/docs/Web/MathML/Reference/Element/mover) / [munderover](https://developer.mozilla.org/en-US/docs/Web/MathML/Reference/Element/munderover) | An explicit `accent`/`accentunder="true"` renders that script at full size (not shrunk), matching an accent placed directly over/under the base; otherwise it's treated as a moving limit and shrunk one script level, like a sub/superscript. An absent or invalid `accent`/`accentunder` attribute is `false` as MathML Core §3.4.2 says, except that a script that is an `mo` takes its own `accent` attribute, or is an accent when it is one of the common accent characters, as WebKit does (MathML 3's operator dictionary); the base's core operator is not consulted |
| `mmultiscripts` | [mmultiscripts](https://developer.mozilla.org/en-US/docs/Web/MathML/Reference/Element/mmultiscripts) | Pre- and post-script pairs (`<mprescripts/>`-separated), including the `<none/>` placeholder for an omitted half of a pair |

## Tables and Matrices

| Element | MDN Reference | Notes |
|---------|---------------|-------|
| `mtable` | [mtable](https://developer.mozilla.org/en-US/docs/Web/MathML/Reference/Element/mtable) | A real grid: each column sized to its widest cell, each row to its tallest, centered on the table's own vertical center. `columnspan` and `rowspan` on an `mtd` are honored (`rowspan="0"` runs to the end of the table; a spanning cell is centered over what it spans), and the cells touch: MathML Core has no gap between them, only each `mtd`'s own padding. Each `mtr` is a box of its own. Per-column/per-row `columnalign`/`rowalign` are parsed but every cell is currently centered regardless of the requested alignment — an accepted gap |
| `mtr` / `mlabeledtr` | [mtr](https://developer.mozilla.org/en-US/docs/Web/MathML/Reference/Element/mtr) / [mlabeledtr](https://developer.mozilla.org/en-US/docs/Web/MathML/Reference/Element/mlabeledtr) | `mlabeledtr`'s label cell is parsed and carried on the row but not yet drawn (equation numbering is a rare feature for a v1) — an accepted gap |
| `mtd` | [mtd](https://developer.mozilla.org/en-US/docs/Web/MathML/Reference/Element/mtd) | Cell content is laid out with `displaystyle="false"` unless the `mtable` says `displaystyle="true"` |

## CSS Properties of Math

| Property | Notes |
|----------|-------|
| `math-style` | `normal` (display style) or `compact` (inline style), inherited. The user-agent stylesheet gives `<math>` `compact`, and `<math display="block">` `normal`. A value that differs from the one the element would inherit replaces the `displaystyle` attribute on that element and its subtree; a value equal to the inherited one does not override an explicit `displaystyle` (the cascade keeps no "declared" bit). The layout reads it for fractions, large operators and limits |
| `math-depth` | `auto-add`, `add(<integer>)` or an `<integer>`, inherited. An integer sets the script depth, `add()` changes it, and either replaces `scriptlevel` on the element. `auto-add` is what the script and fraction elements already do and changes nothing. A value equal to the one inherited does not apply again |
| `math-shift` | `normal` or `compact`, inherited. `compact` is the cramped style, in which a superscript rises by `SuperscriptShiftUpCramped` instead of `SuperscriptShiftUp`. What is under a radical's bar, in a denominator and in a subscript is cramped without it |

## On a Screen: Pointer, Hover, Cursors and Links

The elements of a formula take part in what a screen host asks of a document. `GetElementAt` and `GetCursorAt` find the innermost element under a point (a token shows the
text cursor, and `cursor` and `pointer-events` on a formula element are honored), `GetElementBounds` finds an element of a formula by its `id`, `:hover` and `:focus` rules apply to
them (a formula whose elements a rule of that kind reaches is restyled by loading the document again rather than in place), and an `a` element with an `href` is a link of the document:
`Annotations.Links` has a rectangle for it, and a PDF gets a link annotation there. Selecting the text of a formula is not supported: a formula is one unit to the selection.

## Operator Dictionary

An `<mo>`'s `form`/`stretchy`/`symmetric`/`largeop`/`movablelimits`/`lspace`/`rspace` — whichever the
author doesn't set explicitly — resolve from MathML Core's own [operator
dictionary](https://w3c.github.io/mathml-core/#operator-dictionary) (Appendix B): the character's `form`
classifies it into one of 13 categories, each with its own spacing and property defaults (e.g. `+`/`-`
get a slightly tighter space than a relational operator like `=`; parentheses and other fence characters
default to `stretchy`/`symmetric` with zero space). An operator matching no category (most identifiers
used as `mo`, or an unrecognized character) falls back to a flat default matching MathML's own
`thickmathspace`.

## Stretchy Operators

A single-character `mo` that's stretchy — `stretchy="true"`/`fence="true"` explicit, or (per the
operator dictionary above) a character the dictionary marks stretchy by default, like `(`/`)`/`{`/`}` —
inside an `mrow` stretches vertically to match the tallest non-stretchy sibling in that row, per MathML Core §5.3.2's
"shape a stretchy glyph" algorithm: the font's `MATH` table `MathVariants` pre-sized glyph variants (e.g.
a font's several progressively taller parenthesis glyphs) are tried first, and if none is tall enough, a
taller shape is assembled from the font's `GlyphAssembly` parts (a top cap, a repeatable extender, and a
bottom cap, for a typical fence) — the same construction real browsers use, so arbitrarily tall content
(deeply nested fractions inside parentheses, a large matrix, ...) stretches the fence to match rather than
clamping at the font's largest pre-sized step.

An operator that stretches along the inline axis (an arrow, an overbar, a brace) in an `munder`, `mover` or `munderover` grows to the width of the widest other child, from the font's horizontal variants or glyph assembly; `minsize` and `maxsize` hold that width. An under or over script is placed by the parameters of its case — the large-operator limit constants for an operator with `largeop`, the stretch stack constants for a horizontally stretchy base, the over/underbar constants and `AccentBaseHeight` otherwise (the `accent` and `accentunder` attributes decide which).

## Fallback When No `MATH` Table Is Present

A font with no `MATH` table (the common case for ordinary text fonts — only dedicated math fonts like STIX Two Math or Latin
Modern Math carry one; it is also what a `<math>` element gets when the host has no math font installed at all) still renders a formula: every constant the layout algorithm needs falls back to
what MathML Core derives from the font's own metrics where the font has them (the axis is half the x-height; a fraction's rule and gaps are the underline
thickness and multiples of it; the shifts and baseline drops of fractions, stacks and scripts are none) and otherwise a fixed ratio of the current
font size (e.g. axis height ≈ 0.25em, fraction rule thickness ≈ 0.04em) —
MathML Core's own documented fallback strategy for this case. Structural correctness (fractions,
radicals, scripts, tables) is preserved; stretchy operators fall back to their plain, unstretched glyph,
since `MathVariants` data doesn't exist to stretch from.

## Elementary Math

`mstack`/`mlongdiv`/`msgroup`/`msrow`/`mscarries`/`mscarry`/`msline` (MathML 3 §3.5, dropped entirely by
MathML Core) are **not supported** — arithmetic-stack/long-division layout is a large, separate algorithm
with no browser reference implementation to check against, and is rare outside elementary-education
material. An unrecognized element degrades to a plain row of its children.

## Actions and Semantic Annotations

| Element | MDN Reference | Notes |
|---------|---------------|-------|
| `maction` | [maction](https://developer.mozilla.org/en-US/docs/Web/MathML/Reference/Element/maction) | Renders only its selected child (`selection`, 1-based, default 1) or its first child — MathML Core itself reduces `maction` to this minimal behavior; PDF has no notion of the toggle/tooltip/statusline interactivity MathML 3 otherwise defines for it |
| `semantics` | [semantics](https://developer.mozilla.org/en-US/docs/Web/MathML/Reference/Element/semantics) | Renders only its first child (the presentation-markup branch) |
| `annotation` / `annotation-xml` | [annotation](https://developer.mozilla.org/en-US/docs/Web/MathML/Reference/Element/annotation) | Never laid out or painted — semantic/source-format metadata only |

## Content MathML

Content MathML (`<apply>`, `<ci>`, `<cn>`, and the rest of the semantic/functional markup vocabulary) is
**not supported at all**. It's rarely authored directly (most tools that produce it also produce an
equivalent presentation-MathML rendering, typically via a `<semantics>` wrapper — see
[Actions and Semantic Annotations](#actions-and-semantic-annotations) above), and implementing it would
require an entirely separate semantic-to-visual layout layer.

---

## LaTeX Math

LaTeX is not read unless asked for: set `HtmlDocumentOptions.EnableTexMath` (`PdfGenerateConfig.EnableTexMath`, the CLI's `--tex-math`). The document is then searched, before it is styled, for

- `span` and `div` elements with class `math`, as Markdown processors write them (`<span class="math">\(x^2\)</span>`, `<div class="math">\[x^2\]</div>`; a `div` or a `\[…\]`/`$$…$$` formula is display math);
- `\(…\)`, `\[…\]`, `$$…$$` and `$…$` in running text. A `$` opens a formula only when what follows is not a space and not an amount of money (`$5 or`), and one closes it only when it does not follow a space or come before a digit; write `\$` for a dollar sign. Text inside `code`, `pre`, `kbd`, `samp`, `script`, `style`, `textarea`, `template`, `svg` and `math` is left alone.

Each formula becomes a `<math>` element (`display="block"` for display math) holding the converted MathML and an `<annotation encoding="application/x-tex">` with the source, so the [MathML engine](#token-elements) lays it out and the PDF carries it as a tagged formula like any other.

The converter reads a core subset of TeX math: scripts (`^`, `_`, `'`) and the limits of large operators (`\sum`, `\prod`, `\bigcup`, `\lim`, `\max`... above and below in display style, beside it for `\int`); `\frac`, `\dfrac`, `\tfrac`, `\binom`, `\sqrt` with an index; `\left…\right` stretchy delimiters; Greek letters and the common symbol, relation, operator and arrow commands; named functions (`\sin`, `\log`, `\operatorname{…}`); accents and over/underlines and braces (`\hat`, `\vec`, `\overline`, `\underbrace`…); `\text` and the font commands (`\mathrm`, `\mathbf`, `\mathbb`, `\mathcal`, `\mathfrak`, `\mathsf`, `\mathtt`); spaces (`\,`, `\;`, `\quad`…); `\displaystyle` and its relatives; `\boxed`, `\cancel`, `\phantom`; and the `matrix`, `pmatrix`, `bmatrix`, `Bmatrix`, `vmatrix`, `Vmatrix`, `cases`, `aligned` and `array` environments. A command or environment it does not know is drawn as an `<merror>` naming it, so a document shows where a formula went wrong; macros (`\newcommand`), packages and the rest of LaTeX are not read.

## Accessibility

A `<math>` element is one `Math` node in the [accessibility tree](accessibility.md#svg-and-mathml). It is named by `aria-labelledby`, `aria-label`,
`alttext` or a `text/plain` `<annotation>` inside `<semantics>`, in that order; with none of them it is said in English from its structure (fractions,
roots, scripts, sums and limits, fences, tables, the common operators and Greek letters). The speech is plain by design: an author who needs a precise
reading gives one. No `/ActualText` is set on the formula; the original MathML travels as an Associated File instead.

## Accepted Gaps

Each gap noted above with "an accepted gap" is deliberately not implemented. In summary:

- `mfrac[bevelled]` and `menclose`'s notation marks are parsed but not drawn — neither is part of MathML
  Core at all (Chromium/WebKit don't render them either; Firefox's support for them is a pre-Core legacy
  holdover).
- No `MathKernInfo` (sub/superscript corner) kerning — confirmed optional even under MathML Core itself.
- `mtable`/`mtr` cell/row alignment attributes (`columnalign`/`rowalign`) are parsed but every cell
  centers — not part of MathML Core (Chromium/WebKit don't support it either).
- `mlabeledtr`'s label is parsed but not drawn — not part of MathML Core (Chromium/WebKit don't support
  it either).
- Elementary math (`mstack`/`mlongdiv` and its children) and Content MathML are not implemented at all —
  both dropped entirely by MathML Core.
- A formula is always laid out in the `horizontal-tb` writing mode, and its elements do not float (the UA sheet forces both). It is set right to left
  by `dir="rtl"` or `direction: rtl`: the parts of each element trade places, so a row runs from the right, scripts come before the base and a fraction's
  explicit width starts the content at the right. An operator that has a mirror image (a brace, a parenthesis, a bracket) is drawn as it; the radical sign takes its font's `rtlm` form.
- `display: block`/`inline-block`/`table`/`flex`... on a MathML element other than `<math>` is not honored as a CSS box: its elements are laid out by the formula.
