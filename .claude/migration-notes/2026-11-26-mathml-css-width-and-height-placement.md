# MathML elements with a CSS width or height place their content as MathML Core says

A fraction or an element with under/over scripts that has a CSS `width` wider (or narrower) than its content keeps the content centered on the middle of its box;
it used to sit at the start. An element whose CSS `height` is shorter than its content keeps its baseline where the content has it, and what does not fit
overflows below, where it used to move the baseline up to fit the box.
