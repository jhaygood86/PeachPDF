# Two stretch-size tests that depend on the default math font

- `stretch-along-block-axis-001.html` ("Only operators with a stretchy property and block stretch axis"): three stretchy operators of different font sizes in a row stretch to 75 px where the target is the tallest of their unstretched glyphs (50 px). The size the row takes for a stretchy operator is its text line, not its glyph. Chrome passes.
- `stretchy-largeop-with-default-font-2.html`: a non-stretchy large operator should be wider in display style than outside it with the default font. Only Firefox passes.

Tracking issue: not yet filed.
