# An mtr element has a rectangle of its own

A table row (`mtr`) had no box: `getBoundingClientRect()` on it answered zeros and a background or border set on it was not drawn. It is now a box as wide as
the table and as tall as its cells, so a script reads where it is and a rule styling it applies.
