# MathML: fonts with no MATH table, operator details, `display: ... math`

**Before.** A formula set in a font with no `MATH` table (an ordinary text font) used fixed ratios of the font size for the axis height, a fraction's rule and gaps and the shifts of fractions, stacks and scripts. An infix `|` or `∼` was looked up under another form and could stretch; `/` between operands had no space; operators were never mirrored in a right-to-left formula; `minsize` and `maxsize` percentages were of the line the operator is set in; `display: block math` and `inline math` were rejected as invalid values; `getComputedStyle(el).overflow` was empty.

**Now.**
- With no `MATH` table the fraction constants come from the font as MathML Core says: the axis is half the x-height, a rule and its gaps are the underline thickness (three times it in display style, a stack's gap three and seven times), shifts and the script baseline drops are none. A formula in an ordinary text font can look different from before.
- An infix `|` or `∼` is not stretched and has the default spacing; `/` has 4/18 em on each side.
- In a right-to-left formula an operator with a Unicode mirror image (`(`, `{`, `∫`...) is drawn mirrored.
- `minsize`/`maxsize` percentages and the default `minsize` are of the operator's glyph; a target of no size with a written `minsize` is `minsize/2` around the math axis.
- `display: block math` is `block` and `inline math` is `inline-block`; `overflow` resolves to its axes.
- The elements a script puts in a token (`mi` with an `mtext` in it) report their rectangle where the formula draws them; a token's margin, border and padding move them.
- A large operator that is not symmetric sits on the baseline; one with an italic correction moves its subscript back by it.

**Why.** The WPT MathML testharness tests, each checked against Chrome, Firefox and Safari results.
