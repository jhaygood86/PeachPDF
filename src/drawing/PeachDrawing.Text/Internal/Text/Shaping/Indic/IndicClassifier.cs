namespace PeachDrawing.Text.Internal.Text.Shaping.Indic
{
    /// <summary>
    /// The Indic category and position of a character, derived from the Unicode Indic syllabic and positional categories by the
    /// rules of HarfBuzz's <c>gen-indic-table.py</c>.
    /// </summary>
    internal static class IndicClassifier
    {
        public static (IndicCategory Category, IndicPosition Position) Classify(int codepoint)
        {
            IndicCategory category = IndicCategory.X;
            IndicPosition position = IndicPosition.End;
            Block block = BlockOf(codepoint);

            if (block != Block.None)
            {
                IndicSyllabicCategory syllabic = IndicSyllabicCategoryTable.Of(codepoint);
                category = CategoryOf(syllabic);
                IndicPositionalCategory positional = IndicPositionalCategoryTable.Of(codepoint);
                if (category == IndicCategory.SM && positional == IndicPositionalCategory.NotApplicable)
                    category = IndicCategory.SMPst;
                position = PositionOf(positional);
            }

            category = Override(codepoint) ?? category;

            switch (category)
            {
                case IndicCategory.C or IndicCategory.CS or IndicCategory.Ra or IndicCategory.CM or IndicCategory.V
                    or IndicCategory.Placeholder or IndicCategory.DottedCircle:
                    position = IndicPosition.BaseC;
                    break;
                case IndicCategory.M or IndicCategory.MPst:
                    position = MatraPosition(codepoint, position, block);
                    break;
                case IndicCategory.SM or IndicCategory.SMPst or IndicCategory.A or IndicCategory.Symbol:
                    position = IndicPosition.Smvd;
                    break;
                case IndicCategory.H or IndicCategory.RS:
                    break;
                default:
                    position = IndicPosition.End;
                    break;
            }

            if (codepoint == 0x0A51)
                position = IndicPosition.BelowC;
            else if (codepoint == 0x0B01)
                position = IndicPosition.BeforeSub;

            return (category, position);
        }

        private enum Block
        {
            None, Other, Devanagari, Bengali, Gurmukhi, Gujarati, Oriya, Tamil, Telugu, Kannada, Malayalam,
        }

        private static Block BlockOf(int codepoint) => codepoint switch
        {
            0x00A0 or 0x25CC => Block.Other,
            <= 0x00FF => Block.Other,
            >= 0x0900 and <= 0x097F => Block.Devanagari,
            >= 0x0980 and <= 0x09FF => Block.Bengali,
            >= 0x0A00 and <= 0x0A7F => Block.Gurmukhi,
            >= 0x0A80 and <= 0x0AFF => Block.Gujarati,
            >= 0x0B00 and <= 0x0B7F => Block.Oriya,
            >= 0x0B80 and <= 0x0BFF => Block.Tamil,
            >= 0x0C00 and <= 0x0C7F => Block.Telugu,
            >= 0x0C80 and <= 0x0CFF => Block.Kannada,
            >= 0x0D00 and <= 0x0D7F => Block.Malayalam,
            >= 0x1000 and <= 0x109F => Block.Other,
            >= 0x1780 and <= 0x17FF => Block.Other,
            >= 0x1CD0 and <= 0x1CFF => Block.Other,
            >= 0x2000 and <= 0x209F => Block.Other,
            >= 0xA8E0 and <= 0xA8FF => Block.Other,
            >= 0xA9E0 and <= 0xA9FF => Block.Other,
            >= 0xAA60 and <= 0xAA7F => Block.Other,
            >= 0x11B00 and <= 0x11B5F => Block.Other,
            >= 0x116D0 and <= 0x116FF => Block.Other,
            _ => Block.None,
        };

        private static IndicCategory CategoryOf(IndicSyllabicCategory syllabic) => syllabic switch
        {
            IndicSyllabicCategory.Avagraha => IndicCategory.Symbol,
            IndicSyllabicCategory.Bindu => IndicCategory.SM,
            IndicSyllabicCategory.Visarga or IndicSyllabicCategory.GeminationMark or IndicSyllabicCategory.SyllableModifier => IndicCategory.SM,
            IndicSyllabicCategory.BrahmiJoiningNumber or IndicSyllabicCategory.ConsonantPlaceholder
                or IndicSyllabicCategory.Number or IndicSyllabicCategory.NumberJoiner => IndicCategory.Placeholder,
            IndicSyllabicCategory.CantillationMark => IndicCategory.A,
            IndicSyllabicCategory.Consonant or IndicSyllabicCategory.ConsonantDead or IndicSyllabicCategory.ConsonantHeadLetter
                or IndicSyllabicCategory.ConsonantInitialPostfixed => IndicCategory.C,
            IndicSyllabicCategory.ConsonantFinal or IndicSyllabicCategory.ConsonantMedial or IndicSyllabicCategory.ConsonantSubjoined
                or IndicSyllabicCategory.ConsonantSucceedingRepha => IndicCategory.CM,
            IndicSyllabicCategory.ConsonantKiller or IndicSyllabicCategory.PureKiller or IndicSyllabicCategory.VowelDependent => IndicCategory.M,
            IndicSyllabicCategory.ConsonantPrecedingRepha => IndicCategory.Repha,
            IndicSyllabicCategory.ConsonantWithStacker => IndicCategory.CS,
            IndicSyllabicCategory.InvisibleStacker or IndicSyllabicCategory.Virama => IndicCategory.H,
            IndicSyllabicCategory.Joiner => IndicCategory.Zwj,
            IndicSyllabicCategory.NonJoiner => IndicCategory.Zwnj,
            IndicSyllabicCategory.Nukta or IndicSyllabicCategory.ToneMark => IndicCategory.N,
            IndicSyllabicCategory.RegisterShifter => IndicCategory.RS,
            IndicSyllabicCategory.Vowel or IndicSyllabicCategory.VowelIndependent => IndicCategory.V,
            _ => IndicCategory.X,
        };

        private static IndicCategory? Override(int codepoint) => codepoint switch
        {
            0x2015 or 0x2022 or (>= 0x25FB and <= 0x25FE) or 0x09FC or 0x0C80 or 0x0D04 or 0x104A or 0x17D9 => IndicCategory.Placeholder,
            0x0930 or 0x09B0 or 0x09F0 or 0x0A30 or 0x0AB0 or 0x0B30 or 0x0BB0 or 0x0C30 or 0x0CB0 or 0x0D30 => IndicCategory.Ra,
            0x0953 or 0x0954 or (>= 0x11301 and <= 0x11303) => IndicCategory.SM,
            0x0A40 => IndicCategory.MPst,
            0x0A72 or 0x0A73 => IndicCategory.C,
            (>= 0x1CE2 and <= 0x1CE8) or 0x1CED => IndicCategory.A,
            (>= 0xA8F2 and <= 0xA8F7) or (>= 0x1CE9 and <= 0x1CEC) or (>= 0x1CEE and <= 0x1CF1) => IndicCategory.Symbol,
            0x0A51 => IndicCategory.M,
            0x1133B or 0x1133C or 0x0AFB or 0x0B55 => IndicCategory.N,
            0x25CC => IndicCategory.DottedCircle,
            _ => null,
        };

        private static IndicPosition PositionOf(IndicPositionalCategory positional) => positional switch
        {
            IndicPositionalCategory.Left => IndicPosition.PreC,
            IndicPositionalCategory.Top or IndicPositionalCategory.TopAndLeft => IndicPosition.AboveC,
            IndicPositionalCategory.Bottom or IndicPositionalCategory.TopAndBottom or IndicPositionalCategory.TopAndBottomAndLeft => IndicPosition.BelowC,
            IndicPositionalCategory.Right or IndicPositionalCategory.BottomAndRight or IndicPositionalCategory.LeftAndRight
                or IndicPositionalCategory.TopAndBottomAndRight or IndicPositionalCategory.TopAndLeftAndRight
                or IndicPositionalCategory.TopAndRight => IndicPosition.PostC,
            IndicPositionalCategory.Overstruck => IndicPosition.AfterMain,
            IndicPositionalCategory.VisualOrderLeft => IndicPosition.PreM,
            _ => IndicPosition.End,
        };

        private static IndicPosition MatraPosition(int codepoint, IndicPosition position, Block block) => position switch
        {
            IndicPosition.PreC => IndicPosition.PreM,
            IndicPosition.PostC => block switch
            {
                Block.Devanagari => IndicPosition.AfterSub,
                Block.Telugu => codepoint <= 0x0C42 ? IndicPosition.BeforeSub : IndicPosition.AfterSub,
                Block.Kannada => codepoint is < 0x0CC3 or > 0x0CD6 ? IndicPosition.BeforeSub : IndicPosition.AfterSub,
                Block.Bengali or Block.Gurmukhi or Block.Gujarati or Block.Oriya or Block.Tamil or Block.Malayalam => IndicPosition.AfterPost,
                _ => IndicPosition.AfterSub,
            },
            IndicPosition.AboveC => block switch
            {
                Block.Gurmukhi => IndicPosition.AfterPost,
                Block.Oriya => IndicPosition.AfterMain,
                Block.Telugu or Block.Kannada => IndicPosition.BeforeSub,
                _ => IndicPosition.AfterSub,
            },
            IndicPosition.BelowC => block switch
            {
                Block.Gurmukhi or Block.Gujarati or Block.Tamil or Block.Malayalam => IndicPosition.AfterPost,
                Block.Telugu or Block.Kannada => IndicPosition.BeforeSub,
                _ => IndicPosition.AfterSub,
            },
            _ => position,
        };
    }
}
