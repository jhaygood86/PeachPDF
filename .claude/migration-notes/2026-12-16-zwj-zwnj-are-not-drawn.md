# ZWJ and ZWNJ are no longer drawn as visible marks

Before: in a font that has its own glyph for the zero-width joiner or non-joiner (Nirmala UI, Noto Sans Devanagari), the glyph
was painted, often as a vertical line through the word. Now: nothing is drawn and they take no room, as in browsers. They still
affect shaping (conjuncts, ligatures, joining) as before.
