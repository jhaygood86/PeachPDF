namespace PeachDrawing.Text.Internal.Text.Shaping.Indic
{
    /// <summary>The character classes the Indic syllable grammar is written over - HarfBuzz's <c>indic_category_t</c>.</summary>
    internal enum IndicCategory : byte
    {
        X, C, V, N, H, Zwnj, Zwj, M, SM, A, Placeholder, DottedCircle, RS, MPst, Repha, Ra, CM, Symbol, CS, SMPst,
    }

    /// <summary>Where a character sits in a syllable, left to right - HarfBuzz's <c>ot_position_t</c>.</summary>
    internal enum IndicPosition : byte
    {
        Start, RaToBecomeReph, PreM, PreC, BaseC, AfterMain, AboveC, BeforeSub, BelowC, AfterSub, BeforePost, PostC, AfterPost, Smvd, End,
    }

    /// <summary>What kind of syllable the Indic grammar read.</summary>
    internal enum IndicSyllableType : byte
    {
        Consonant, Vowel, Standalone, Symbol, Broken, NonIndic,
    }
}
