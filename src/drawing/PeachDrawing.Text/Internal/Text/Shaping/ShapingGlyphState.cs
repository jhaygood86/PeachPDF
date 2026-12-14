namespace PeachDrawing.Text.Internal.Text.Shaping
{
    /// <summary>
    /// What a shaper that masks features to glyphs remembers about one glyph while it shapes: HarfBuzz's per-glyph info. A glyph
    /// carries it only inside such a shaper; it is removed before the run is returned.
    /// </summary>
    internal sealed class ShapingGlyphState
    {
        /// <summary>The bit every glyph has, which a feature that applies everywhere asks for.</summary>
        public const uint GlobalMask = 1;

        public uint Mask = GlobalMask;
        public int Syllable;
        public byte SyllableType;
        public byte Category;
        public byte Position;
        public bool IsZwj;
        public bool IsZwnj;

        /// <summary>A character that is invisible by definition, until a substitution replaces its glyph.</summary>
        public bool IsDefaultIgnorable;

        /// <summary>Whether this is a letter, a mark or another character a word goes on through, so that the glyph after it is not
        /// at the start of a word.</summary>
        public bool IsWordCharacter;

        public bool Substituted;
        public bool Ligated;
        public bool Multiplied;

        public ShapingGlyphState Clone() => (ShapingGlyphState)MemberwiseClone();
    }

    /// <summary>
    /// Which glyphs one lookup of a masking shaper may act on and match across. The default value is no restriction at all, which
    /// is how every other shaper applies its lookups.
    /// </summary>
    /// <param name="Mask">The feature bits a glyph needs one of; zero means the lookup is not scoped.</param>
    /// <param name="PerSyllable">Whether a match may not leave the syllable it starts in.</param>
    /// <param name="AutoZwnj">Whether the context around a substitution is matched past a ZWNJ.</param>
    /// <param name="AutoZwj">Whether the input of a substitution is matched past a ZWJ.</param>
    internal readonly record struct LookupScope(uint Mask, bool PerSyllable, bool AutoZwnj, bool AutoZwj)
    {
        public bool IsScoped => Mask != 0;
    }
}
