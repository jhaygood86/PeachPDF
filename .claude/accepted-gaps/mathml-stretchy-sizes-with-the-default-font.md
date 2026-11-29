# A large operator that is no wider in display style with the default math font

`stretchy-largeop-with-default-font-2.html`: a non-stretchy large operator (U+2AFC among them) should be wider and taller in display style than outside it, set in the default math font. The bundled default has no larger variant for it, so the two boxes are the same size; only Firefox, which ships its own math fonts, passes. The result is a property of the font, not of the layout.

Tracking issue: not yet filed.
