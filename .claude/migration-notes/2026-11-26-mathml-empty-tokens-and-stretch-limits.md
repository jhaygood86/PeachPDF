# An empty MathML token has no size; minsize and maxsize on a stretched operator follow Core's formula

A token with no text (`<mn></mn>`) used to be as tall as its font; it now has no height or depth, so it no longer makes a neighboring stretchy operator taller.
When `minsize` or `maxsize` holds a stretched, non-symmetric operator to a size, only the part of its ascent above the math axis is scaled, as MathML Core says,
where the whole ascent used to be.
