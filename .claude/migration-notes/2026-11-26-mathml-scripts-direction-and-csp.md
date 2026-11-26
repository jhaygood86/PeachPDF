---
name: mathml-scripts-direction-and-csp
description: MathML subscripts, superscripts and multiscripts follow MathML Core; formulas can be right to left; a meta Content-Security-Policy blocks inline styles; links are styled only with an href
---

What a document author would see differently:

- **Scripts** (`msub`, `msup`, `msubsup`, `mmultiscripts`): the shifts now come from the font's MATH parameters as MathML Core describes (the base's descent and
  ascent, `SubscriptBaselineDropMin`, `SuperscriptBaselineDropMax`, `SuperscriptBottomMin`, the gap between the two scripts), the superscript starts after the base's
  italic correction, `SpaceAfterScript` follows the scripts, and a superscript in the cramped style (a denominator, a radicand, a subscript, `math-shift: compact`)
  rises less. Before, a fixed rise and drop were used and there was no space after.
- **Right to left**: `dir="rtl"` / `direction: rtl` on a formula or an element reflects what it holds. Before, the direction was ignored.
- **`<math>` defaults**: the user-agent sheet resets `direction`, `text-indent`, `letter-spacing`, `line-height`, `word-spacing`, `font-style` and `font-weight` on `<math>`,
  as MathML Core does, so a formula in italic or bold text is no longer italic or bold as a whole. `display="block"` makes the `<math>` a block with its content centered.
- **Content Security Policy**: a `<meta http-equiv="Content-Security-Policy">` that does not allow inline styles (`style-src`, `style-src-elem`, `style-src-attr`,
  `default-src`) now blocks `<style>` elements and `style` attributes. Before, it was ignored.
- **Links**: `a` without an `href` is no longer blue and underlined (the `:any-link` rule), as in a browser.
- **Scripts that read styles**: `el.style.prop = value` drops a value the property does not take, `CSS.supports(property, value)` answers for real, and
  `"prop" in getComputedStyle(el)` says whether the engine has the property.
- **Tables**: an `mtd` has the padding MathML Core gives it (`0.5ex 0.4em`) and, like any element, its own padding/border/margin, so matrices and tables are a little roomier than before.
