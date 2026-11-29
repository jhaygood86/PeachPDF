# The elements of a formula can be hit, hovered and clicked

A point inside a formula used to resolve to the `math` element however it was inside it. It now resolves to the innermost element there, so `:hover`, `cursor`, `pointer-events` and
click targets work on `mrow`, `mfrac` and the rest, and `GetElementBounds` finds them by `id`. An `a` element of a formula is a link of the document (`Annotations.Links`), and a PDF
gets a link annotation over it. The elements a formula holds as source are numbered with the rest of the document, so the ordinals a script counts are the engine's after a formula too.
