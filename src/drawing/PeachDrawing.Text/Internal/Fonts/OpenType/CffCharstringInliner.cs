using System;
using System.Collections.Generic;

namespace PeachDrawing.Text.Internal.Fonts.OpenType
{
    /// <summary>
    /// Rewrites a charstring with the subroutines it calls written out in
    /// place, so that it draws the same glyph without them.
    /// </summary>
    /// <remarks>
    /// A CJK font factors its repeated strokes into subroutines, and they are
    /// called by number. Dropping the ones a subset does not reach would mean
    /// renumbering every call that is left, and a placeholder for each costs
    /// more than the outlines of a short document: Noto Sans CJK has tens of
    /// thousands of them. Written out, the few the glyphs do call are part of
    /// the glyphs, and deflate finds the repetition again.
    ///
    /// No outline is built and no operator is executed. The walk only has to
    /// follow the operand stack accurately enough to know the number on top
    /// when a call happens, and to step over the two operators whose length is
    /// not implied by their operands.
    ///
    /// Anything unexpected abandons the glyph. Bytes misread here would draw
    /// the wrong outline, so the only safe answer to "I am not sure" is to
    /// leave the charstring, and the subroutines it calls, as they are.
    /// </remarks>
    internal sealed class CffCharstringInliner(CffIndex globalSubrs)
    {
        /// <summary>The nesting limit of Type 2 (Appendix B), which also bounds a subroutine that calls itself.</summary>
        private const int MaxDepth = 10;

        /// <summary>The longest charstring Type 2 allows (Appendix B).</summary>
        private const int MaxLength = 65535;

        private enum Step
        {
            /// <summary>The end of a subroutine: the code that called it carries on.</summary>
            Return,

            /// <summary>The end of the glyph.</summary>
            EndChar,

            /// <summary>Something that cannot be followed.</summary>
            Abandoned,
        }

        private readonly List<byte> _output = [];

        private CffIndex _localSubrs;
        private int _budget;
        private int _hintCount;
        private int _stackDepth;

        /// <summary>The number the last token pushed, and how many bytes it is written as; null when that token is not a number.</summary>
        private (int Value, int Length)? _top;

        /// <summary>
        /// Returns <paramref name="charstring"/> with its subroutines written
        /// out, or null when it cannot be followed or takes more than
        /// <paramref name="budget"/> bytes and calls. What it did take comes
        /// off the budget, so one budget can cover all the glyphs of a font.
        /// </summary>
        public byte[]? TryInline(ReadOnlySpan<byte> charstring, CffIndex localSubrs, ref int budget)
        {
            _output.Clear();
            _localSubrs = localSubrs;
            _budget = budget;
            _hintCount = 0;
            Clear();

            // A return outside a subroutine has nothing to return to.
            if (Walk(charstring, 0) == Step.Abandoned || _output.Count > Math.Min(_budget, MaxLength))
                return null;

            budget = _budget - _output.Count;
            return [.. _output];
        }

        /// <summary>The number a subroutine index is offset by, per the spec.</summary>
        private static int Bias(int count) => count switch
        {
            < 1240 => 107,
            < 33900 => 1131,
            _ => 32768,
        };

        private Step Walk(ReadOnlySpan<byte> code, int depth)
        {
            var pos = 0;
            var copied = 0; // Everything but the calls is copied as it is, in stretches from here to pos.

            while (pos < code.Length)
            {
                int b0 = code[pos];

                if (b0 >= 32 || b0 == 28)
                {
                    var length = NumberLength(b0);

                    if (pos + length > code.Length)
                        return Step.Abandoned;

                    _top = (NumberValue(code[pos..]), length);
                    _stackDepth++;
                    pos += length;
                    continue;
                }

                var operatorLength = 1;

                switch (b0)
                {
                    case 1:  // hstem
                    case 3:  // vstem
                    case 18: // hstemhm
                    case 23: // vstemhm
                        // Each hint takes two operands.
                        _hintCount += _stackDepth / 2;
                        Clear();
                        break;

                    case 19: // hintmask
                    case 20: // cntrmask
                        // Operands still on the stack are an implicit vstem.
                        _hintCount += _stackDepth / 2;
                        Clear();
                        operatorLength += (_hintCount + 7) / 8;

                        if (pos + operatorLength > code.Length)
                            return Step.Abandoned;

                        break;

                    case 10: // callsubr
                    case 29: // callgsubr
                        _output.AddRange(code[copied..pos]);
                        var called = Call(b0 == 10 ? _localSubrs : globalSubrs, depth);

                        if (called != Step.Return)
                            return called;

                        pos++;
                        copied = pos;
                        continue;

                    case 11: // return
                        _output.AddRange(code[copied..pos]);
                        return depth > 0 ? Step.Return : Step.Abandoned;

                    case 14: // endchar
                        _output.AddRange(code[copied..(pos + 1)]);
                        return Step.EndChar;

                    case 12: // escape: a two byte operator, none of which call
                        operatorLength = 2;

                        if (pos + operatorLength > code.Length)
                            return Step.Abandoned;

                        Escape(code[pos + 1]);
                        break;

                    default:
                        // Every other operator consumes its operands.
                        Clear();
                        break;
                }

                pos += operatorLength;
            }

            _output.AddRange(code[copied..]);

            // Running off the end is what a subroutine without a return does,
            // and a glyph without an endchar ends the same way written out.
            return Step.Return;
        }

        private Step Call(CffIndex subrs, int depth)
        {
            // Every call is charged for, so that subroutines which write
            // nothing and call each other many times over run out as well.
            if (_top is not { } top || depth == MaxDepth || --_budget < _output.Count)
                return Step.Abandoned;

            var index = top.Value + Bias(subrs.Count);

            if (index < 0 || index >= subrs.Count)
                return Step.Abandoned;

            // The call consumes the number it was given.
            _output.RemoveRange(_output.Count - top.Length, top.Length);
            _stackDepth--;
            _top = null;

            return Walk(subrs[index], depth + 1);
        }

        /// <summary>
        /// What a two byte operator leaves on the stack. The arithmetic ones
        /// take some operands and leave the rest, and the stems that follow
        /// are counted from what is left.
        /// </summary>
        private void Escape(byte op)
        {
            int? change = op switch
            {
                5 or 9 or 14 or 21 or 26 or 28 or 29 => 0,         // not, abs, neg, get, sqrt, exch, index
                3 or 4 or 10 or 11 or 12 or 15 or 18 or 24 => -1,  // and, or, add, sub, div, eq, drop, mul
                20 or 30 => -2,                                    // put, roll
                22 => -3,                                          // ifelse
                23 or 27 => 1,                                     // random, dup
                _ => null,                                         // the flexes, dotsection
            };

            _stackDepth = change is null ? 0 : Math.Max(0, _stackDepth + change.Value);
            _top = null;
        }

        private void Clear()
        {
            _stackDepth = 0;
            _top = null;
        }

        private static int NumberLength(int b0) => b0 switch
        {
            28 => 3,
            <= 246 => 1,
            <= 254 => 2,
            _ => 5,
        };

        /// <summary>The value of a number; of a 16.16 one only the whole part, which is all that could name a subroutine.</summary>
        private static int NumberValue(ReadOnlySpan<byte> code) => code[0] switch
        {
            28 or 255 => (short)((code[1] << 8) | code[2]),
            <= 246 => code[0] - 139,
            <= 250 => ((code[0] - 247) * 256) + code[1] + 108,
            _ => (-(code[0] - 251) * 256) - code[1] - 108,
        };
    }
}
