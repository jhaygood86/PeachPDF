using System.Linq;
using PeachDrawing.Text.Internal.Fonts.OpenType;

namespace PeachDrawing.Text.Tests.Fonts
{
    public class CffCharstringInlinerTests
    {
        private const byte CallSubr = 10;
        private const byte Return = 11;
        private const byte EndChar = 14;
        private const byte HintMask = 19;
        private const byte CntrMask = 20;
        private const byte HMoveTo = 22;
        private const byte CallGSubr = 29;

        private static byte[]? Inline(byte[] charstring, byte[][]? locals = null, byte[][]? globals = null, int budget = 100_000) =>
            new CffCharstringInliner(SyntheticCidCff.ReadIndex(globals ?? []))
                .TryInline(charstring, SyntheticCidCff.ReadIndex(locals ?? []), ref budget);

        private static byte[] Repeat(byte value, int count) => [.. Enumerable.Repeat(value, count)];

        [Theory]
        [InlineData(1, new byte[] { 32 })]                 // -107
        [InlineData(1239, new byte[] { 32 })]
        [InlineData(1240, new byte[] { 28, 0xFB, 0x95 })]  // -1131
        [InlineData(33899, new byte[] { 28, 0xFB, 0x95 })]
        [InlineData(33900, new byte[] { 28, 0x80, 0x00 })] // -32768
        public void ACall_IsReplacedByTheSubroutineItNames_WhateverTheBias(int count, byte[] first)
        {
            byte[][] subrs = [.. Enumerable.Repeat(new[] { Return }, count)];
            subrs[0] = [140, HMoveTo, Return];

            Assert.Equal([140, HMoveTo, EndChar], Inline([.. first, CallSubr, EndChar], locals: subrs));
            Assert.Equal([140, HMoveTo, EndChar], Inline([.. first, CallGSubr, EndChar], globals: subrs));
        }

        [Theory]
        [InlineData(new byte[] { 247, 5 }, 113)]
        [InlineData(new byte[] { 248, 0 }, 364)]
        [InlineData(new byte[] { 251, 0 }, -108)]
        [InlineData(new byte[] { 252, 3 }, -367)]
        [InlineData(new byte[] { 246 }, 107)]
        [InlineData(new byte[] { 28, 0xFF, 0x38 }, -200)]
        [InlineData(new byte[] { 255, 0xFF, 0x38, 0, 0 }, -200)]
        public void ACall_ReadsItsNumberInEveryForm(byte[] number, int value)
        {
            byte[][] subrs = [.. Enumerable.Range(0, 1500).Select(i => new byte[] { 28, (byte)(i >> 8), (byte)i, HMoveTo, Return })];
            int index = value + 1131;

            Assert.Equal([28, (byte)(index >> 8), (byte)index, HMoveTo, EndChar], Inline([.. number, CallSubr, EndChar], locals: subrs));
        }

        [Fact]
        public void TheOperandsUnderACall_StayForTheSubroutine()
        {
            Assert.Equal([150, 160, 5, 170, HMoveTo, EndChar], Inline([150, 160, 32, CallSubr, HMoveTo, EndChar], locals: [[5, 170]]));
        }

        [Fact]
        public void AnEndCharInASubroutine_EndsTheGlyph()
        {
            byte[][] locals = [[33, CallSubr, 142, HMoveTo], [140, HMoveTo, EndChar, 143]];

            Assert.Equal([140, HMoveTo, EndChar], Inline([32, CallSubr, 141, HMoveTo, EndChar], locals));
        }

        [Fact]
        public void ASubroutineWithoutAReturn_GoesBackToItsCaller()
        {
            Assert.Equal([140, HMoveTo, 141, HMoveTo, EndChar], Inline([32, CallSubr, 141, HMoveTo, EndChar], locals: [[140, HMoveTo]]));
        }

        [Theory]
        [InlineData(new byte[] { CallSubr, EndChar })]                       // no number
        [InlineData(new byte[] { CallGSubr, EndChar })]
        [InlineData(new byte[] { 32, HMoveTo, CallSubr, EndChar })]          // the number was used up
        [InlineData(new byte[] { 31, 1, 32, 12, 9, CallSubr, EndChar })]     // the number is computed
        [InlineData(new byte[] { 33, CallSubr, EndChar })]                   // past the end of the INDEX
        [InlineData(new byte[] { 251, 0, CallSubr, EndChar })]               // before its start
        [InlineData(new byte[] { 32, 32, CallSubr, CallSubr, EndChar })]     // the number on top was the first call's
        [InlineData(new byte[] { Return })]                                  // nothing to return to
        [InlineData(new byte[] { 12 })]                                      // cut off
        [InlineData(new byte[] { 28, 0 })]
        [InlineData(new byte[] { 247 })]
        [InlineData(new byte[] { 255, 0, 0, 0 })]
        [InlineData(new byte[] { 139, 139, HintMask })]
        public void WhatCannotBeFollowed_IsAbandoned(byte[] charstring)
        {
            Assert.Null(Inline(charstring, locals: [[Return]], globals: [[Return]]));
        }

        [Theory]
        [InlineData(10, true)]
        [InlineData(11, false)]
        public void CallsNest_TenDeep(int depth, bool followed)
        {
            byte[][] chain = [.. Enumerable.Range(0, depth).Select(i =>
                i == depth - 1 ? new byte[] { 140, HMoveTo, Return } : [(byte)(33 + i), CallSubr, Return])];

            Assert.Equal(followed ? [140, HMoveTo, EndChar] : null, Inline([32, CallSubr, EndChar], chain));
        }

        [Fact]
        public void ASubroutineThatCallsItself_IsAbandoned()
        {
            Assert.Null(Inline([32, CallSubr, EndChar], locals: [[32, CallSubr, Return]]));
        }

        [Theory]
        [InlineData(0, 0)]
        [InlineData(1, 1)]
        [InlineData(8, 1)]
        [InlineData(9, 2)]
        [InlineData(16, 2)]
        [InlineData(17, 3)]
        public void AMask_HasABitForEveryHint_IncludingThoseASubroutineDeclared(int hints, int maskBytes)
        {
            // Mask bytes that read as calls: taking one too few or too many loses or misreads the call after them.
            byte[] mask = Repeat(CallSubr, maskBytes);
            byte[] stems = [.. Repeat(139, hints * 2), 18];
            byte[][] locals = [[.. stems, Return], [140, HMoveTo, Return]];

            Assert.Equal([.. stems, HintMask, .. mask, 140, HMoveTo, EndChar], Inline([32, CallSubr, HintMask, .. mask, 33, CallSubr, EndChar], locals));
        }

        [Theory]
        [InlineData(new byte[] { 1 })]
        [InlineData(new byte[] { 3 })]
        [InlineData(new byte[] { 18 })]
        [InlineData(new byte[] { 23 })]
        [InlineData(new byte[] { HintMask, 0, 0 })] // the stems before a mask need no operator of their own
        [InlineData(new byte[] { CntrMask, 0, 0 })]
        public void EveryStemOperator_CountsItsHints_AndNotTheWidthBeforeThem(byte[] stemOperator)
        {
            byte[] nineHints = [.. Repeat(139, 19), .. stemOperator];

            Assert.Equal([.. nineHints, HintMask, CallSubr, CallSubr, 140, HMoveTo, EndChar],
                Inline([.. nineHints, HintMask, CallSubr, CallSubr, 32, CallSubr, EndChar], locals: [[140, HMoveTo, Return]]));
        }

        [Theory]
        [InlineData(3, 2, 1)]  // and
        [InlineData(4, 2, 1)]  // or
        [InlineData(5, 1, 1)]  // not
        [InlineData(9, 1, 1)]  // abs
        [InlineData(10, 2, 1)] // add
        [InlineData(11, 2, 1)] // sub
        [InlineData(12, 2, 1)] // div
        [InlineData(14, 1, 1)] // neg
        [InlineData(15, 2, 1)] // eq
        [InlineData(18, 1, 0)] // drop
        [InlineData(20, 2, 0)] // put
        [InlineData(21, 1, 1)] // get
        [InlineData(22, 4, 1)] // ifelse
        [InlineData(23, 0, 1)] // random
        [InlineData(24, 2, 1)] // mul
        [InlineData(26, 1, 1)] // sqrt
        [InlineData(27, 1, 2)] // dup
        [InlineData(28, 2, 2)] // exch
        [InlineData(29, 2, 2)] // index
        [InlineData(30, 2, 0)] // roll
        public void AnArithmeticOperator_LeavesWhatItDidNotTake_AndWhatItMade(byte op, int takes, int makes)
        {
            // Seventeen numbers are eight hints and a width, so one mask byte; eighteen are nine hints, so two.
            foreach (var (numbers, maskBytes) in new[] { (17, 1), (18, 2) })
            {
                byte[] code = [.. Repeat(139, numbers - makes), .. Repeat(140, takes), 12, op, 1, HintMask, .. Repeat(CallSubr, maskBytes)];

                Assert.Equal([.. code, 140, HMoveTo, EndChar], Inline([.. code, 32, CallSubr, EndChar], locals: [[140, HMoveTo, Return]]));
            }
        }

        [Fact]
        public void ACall_TakesItsOwnNumberOffTheStack()
        {
            byte[] numbers = Repeat(139, 17);
            byte[] hints = [1, HintMask, CallSubr]; // eight and a width; nine would need another mask byte

            Assert.Equal([.. numbers, .. hints, EndChar], Inline([.. numbers, 32, CallSubr, .. hints, 32, CallSubr, EndChar], locals: [[Return]])!);
        }

        [Fact]
        public void OperatorsThatTakeMoreThanThereIs_LeaveAnEmptyStack()
        {
            byte[] code = [.. Enumerable.Repeat(new byte[] { 12, 30 }, 20).SelectMany(roll => roll), 1, HintMask];

            Assert.Equal([.. code, EndChar], Inline([.. code, 32, CallSubr, EndChar], locals: [[Return]])!);
        }

        [Fact]
        public void AFlex_ClearsTheStack()
        {
            // What the flex took would otherwise count as hints, and the mask would be longer.
            byte[] flexThenAHint = [.. Repeat(139, 16), 12, 35, 139, 139, 1];

            Assert.Equal([.. flexThenAHint, HintMask, CallSubr, 140, HMoveTo, EndChar],
                Inline([.. flexThenAHint, HintMask, CallSubr, 32, CallSubr, EndChar], locals: [[140, HMoveTo, Return]]));
        }

        [Fact]
        public void TheBudget_IsTheMostItWrites()
        {
            byte[] glyph = [140, HMoveTo, 140, HMoveTo, EndChar];

            Assert.Equal(glyph, Inline(glyph, budget: glyph.Length));
            Assert.Null(Inline(glyph, budget: glyph.Length - 1));
        }

        [Fact]
        public void AGlyphLongerThanACharstringMayBe_IsAbandoned()
        {
            byte[][] half = [[.. Repeat(139, 32767), Return]];

            Assert.Equal(65535, Inline([32, CallSubr, 32, CallSubr, EndChar], half)!.Length);
            Assert.Null(Inline([139, 32, CallSubr, 32, CallSubr, EndChar], half));
        }

        [Fact]
        public void CallsThatWriteNothing_RunOutOfBudgetToo()
        {
            // Ten levels that each call the next 200 times: 200^9 calls and not one byte.
            byte[][] levels = [.. Enumerable.Range(0, 10).Select(i =>
                i == 9 ? new[] { Return } : [.. Enumerable.Range(0, 200).SelectMany(_ => new byte[] { (byte)(33 + i), CallSubr }), Return])];

            Assert.Null(Inline([32, CallSubr, EndChar], levels));
        }

        [Fact]
        public void OneInliner_StartsEachGlyphAfresh()
        {
            var inliner = new CffCharstringInliner(CffIndex.Empty);
            var first = SyntheticCidCff.ReadIndex([140, HMoveTo, Return]);
            var second = SyntheticCidCff.ReadIndex([141, HMoveTo, Return]);
            byte[] nineHints = [.. Repeat(139, 18), 1];
            byte[] oneHint = [139, 139, 1, HintMask, CallSubr];

            var budget = 1000;
            var tooLittle = 1;

            Assert.Equal([.. nineHints, 140, HMoveTo, EndChar], inliner.TryInline([.. nineHints, 32, CallSubr, EndChar], first, ref budget));
            Assert.Null(inliner.TryInline(Repeat(139, 16), first, ref tooLittle));

            // One hint, so one mask byte, whatever the glyphs before declared or left behind.
            Assert.Equal([.. oneHint, 141, HMoveTo, EndChar], inliner.TryInline([.. oneHint, 32, CallSubr, EndChar], second, ref budget));
        }

        [Fact]
        public void TheBudget_IsLeftWithWhatTheGlyphDidNotTake()
        {
            var budget = 100;

            new CffCharstringInliner(CffIndex.Empty)
                .TryInline([32, CallSubr, 32, CallSubr, EndChar], SyntheticCidCff.ReadIndex([140, HMoveTo, Return]), ref budget);

            Assert.Equal(100 - 5 - 2, budget); // five bytes and two calls
        }
    }
}
