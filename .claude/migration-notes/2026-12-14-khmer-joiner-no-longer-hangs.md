# Khmer text with a stray ZWJ or ZWNJ renders

A Khmer letter or sign followed by a zero-width joiner or non-joiner that no sign follows, such as `ក&zwnj;`,
used to make layout run until memory was exhausted (since 0.9.21). It now renders, with the joiner drawn as nothing,
as browsers do.
