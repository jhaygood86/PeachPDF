# An annotation that is given a display is drawn; HTML in a token that is only its text is the token's text

- The user agent now gives `annotation` and `annotation-xml` `display: none`, and an author who writes `display: initial` (or any other display)
  gets the annotation drawn, its content set as boxes, after the first child of its `semantics` (MathML Core, `semantics`; Chrome and Firefox
  both do). Before, an annotation was never drawn, whatever its display. The annotations stay children of their `semantics` for readings
  (`text/plain`) either way.
- A token (or such an annotation) that holds nothing but text, or inline elements that add nothing to it (no box, no change of font, color or
  position), is now drawn as one run of its own text, as a token with no elements is, and is as tall as the ink of that text: before it was
  drawn as separate boxes and as tall as their line. A token that holds an inline-block, an image or a block keeps the line's height.
