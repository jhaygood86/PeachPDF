# MathML: each element of a formula is painted as a box of its own

**Before:** a formula was painted as one unit. `transform`, `clip-path`, `filter`, `opacity`, `background` and `border` on an element inside `<math>` (other than a few handled by the formula itself) had no effect per element, and an absolutely positioned `mspace` in a formula with nothing else was not drawn.

**Now:** every element of a formula is a fragment of its own, so those properties apply to that element, and hit testing, hover, cursors and links work on the elements. All element backgrounds and borders are painted first, then all content, as CSS inline painting orders them. Element decorations snap to CSS pixels. An out-of-flow element is drawn where its offsets put it even when the formula has no size of its own.
