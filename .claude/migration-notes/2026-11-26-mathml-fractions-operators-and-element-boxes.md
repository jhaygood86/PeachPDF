# MathML: fractions in display style, operators, and per-element boxes

What a document author could see before, and what they see now (compare with `git show v0.10.1:docs/supported-mathml-features.md`):

- **A fraction in display style keeps its numerator and denominator at full size** (MathML Core 3.3.2, `math-depth: auto-add`), as TeX sets them in text style. They were always a script level smaller. Display-style fractions are also set with Core's display-style shift and gap constants, and a fraction with `linethickness="0"` is a stack.
- **A large operator in display style (`largeop`, e.g. a summation or integral in `display="block"`) takes the tall variant glyph** (`DisplayOperatorMinHeight`), and a stretchy one-character operator stretches to the ink of the rest of its row, centered on the math axis when symmetric and held between `minsize` and `maxsize`.
- **Operator spacing belongs to the embellished operator** (an `mo`, or a script, fraction, row or padded element built on one), applied around the whole of it; the operator's form follows from where that sits among its parent's non-space-like children.
- **Elements of a formula are boxes**: margin, border, padding, `width`, `height`, `min-*`, `max-*`, `background` and `visibility` apply to them, `mathbackground`, `mathcolor` and `mathsize` map to CSS, and `getBoundingClientRect` and the other layout reads of a script give each element the rectangle the formula laid it out at. An element that is not displayed, floated or positioned is not part of the formula's layout. HTML's own presentational attributes (`color`, `bgcolor`, `width`...) no longer apply inside a formula.
- **`getComputedStyle` answers colors as `rgb()`/`rgba()` and font sizes in pixels.**
