#nullable disable

using System;
using System.Collections.Generic;
using System.Text;

namespace PeachBrackets.Css
{
    internal abstract class LexerBase : IDisposable
    {
        private readonly Stack<ushort> _columns;

        protected LexerBase(TextSource source)
        {
            StringBuffer = Pool.NewStringBuilder();
            _columns = new Stack<ushort>();
            Source = source;
            Current = Symbols.Null;
            Column = 0;
            Line = 1;
        }

        public string FlushBuffer()
        {
            var content = StringBuffer.ToString();
            ResetBuffer();
            return content;
        }

        // Empties the buffer. Clearing one that grew into several chunks (the text of a data: url) allocates an array of its whole length, so a big one is let go of
        // and a small one is taken in its place; a small one is cleared as it is.
        protected void ResetBuffer()
        {
            if (StringBuffer.Capacity > 16 * 1024)
                StringBuffer = new StringBuilder();
            else
                StringBuffer.Clear();
        }

        public void Dispose()
        {
            var isDisposed = StringBuffer == null;
            if (!isDisposed)
            {
                // TextSource owns nothing that needs disposing (an already-decoded
                // ReadOnlyMemory<char> cursor - see TextSource.cs), so only the pooled StringBuilder
                // needs returning here.
                ResetBuffer();
                StringBuffer.ToPool();
                StringBuffer = null;
            }
        }

        public TextPosition GetCurrentPosition()
        {
            return new(Line, Column, Position);
        }

        /// <summary>
        /// Repositions the lexer so the next token is re-lexed from character index
        /// <paramref name="sourceIndex"/> (a raw <see cref="Source"/> index, as returned by
        /// <see cref="InsertionPoint"/>). Unlike setting <see cref="InsertionPoint"/> (whose
        /// <c>BackNative</c> loop is not a faithful inverse across <c>\r\n</c> normalization), this
        /// restores the character stream exactly — line/column tracking is not rewound (it only affects
        /// reported positions, never token content). Used by <see cref="StylesheetComposer"/> to rewind a
        /// CSS-Nesting classification look-ahead so a declaration re-lexes cleanly in value mode.
        /// </summary>
        /// <remarks>
        /// Clears <see cref="_columns"/> rather than leaving it as the abandoned scan left it: those
        /// entries belong to line crossings between <paramref name="sourceIndex"/> and wherever the
        /// look-ahead gave up, none of which are reachable again since we're back before them - keeping
        /// them around would both let a discarded look-ahead's entries sit on the stack forever (a
        /// document with many declarations calls this once per declaration/nested-rule candidate, so
        /// this stack grew without bound over a whole parse - a `dotnet-trace` GC-allocation profile of
        /// the full showcase corpus found it responsible for a quarter of all tracked allocation bytes,
        /// second only to <see cref="StringBuilder"/> growth) and let a later <see cref="Back()"/> pop a
        /// stale value left over from that unrelated scan instead of correctly falling back to <c>1</c>.
        /// </remarks>
        public void RewindTo(int sourceIndex)
        {
            Source.Index = sourceIndex;
            // Non-EOF so the next Advance() actually reads Source[sourceIndex] rather than short-circuiting.
            Current = Symbols.Null;
            _columns.Clear();
        }

        protected char SkipSpaces()
        {
            var c = GetNext();
            while (c.IsSpaceCharacter())
                c = GetNext();
            return c;
        }

        protected char GetNext()
        {
            Advance();
            return Current;
        }

        protected char GetPrevious()
        {
            Back();
            return Current;
        }

        protected void Advance()
        {
            if (Current != Symbols.EndOfFile) AdvanceNative();
        }

        protected void Advance(int distance)
        {
            while (distance-- > 0 && Current != Symbols.EndOfFile) AdvanceNative();
        }

        protected void Back()
        {
            if (InsertionPoint > 0) BackNative();
        }

        protected void Back(int distance)
        {
            while (distance-- > 0 && InsertionPoint > 0) BackNative();
        }

        private void AdvanceNative()
        {
            if (Current == Symbols.LineFeed)
            {
                _columns.Push(Column);
                Column = 1;
                Line++;
            }
            else
            {
                Column++;
            }

            Current = NormalizeForward(Source.ReadCharacter());
        }

        private void BackNative()
        {
            Source.Index -= 1;
            if (Source.Index == 0)
            {
                Column = 0;
                Current = Symbols.Null;
                return;
            }

            var c = NormalizeBackward(Source[Source.Index - 1]);
            if (c == Symbols.LineFeed)
            {
                Column = _columns.Count != 0 ? _columns.Pop() : (ushort)1;
                Line--;
                Current = c;
            }
            else if (c != Symbols.Null)
            {
                Current = c;
                Column--;
            }
        }

        private char NormalizeForward(char symbol)
        {
            if (symbol != Symbols.CarriageReturn) return symbol;
            // A raw '\r' always becomes a logical '\n' here, whether or not it was paired with a
            // following '\n' - the character a token ends up holding then differs from the literal
            // source byte(s) at this position, so a token whose scan crosses this point can't be
            // represented as a plain slice of Source. Lexer resets this when a content run starts and
            // consults it before deciding whether a slice is safe (see Lexer.BeginContentAt/EndContent).
            CrossedCarriageReturn = true;
            if (Source.ReadCharacter() != Symbols.LineFeed) Source.Index--;
            return Symbols.LineFeed;
        }

        // Set by NormalizeForward above; reset by Lexer at the start of each content run it wants to
        // consider slicing directly from Source instead of materializing via FlushBuffer().
        public bool CrossedCarriageReturn { get; set; }

        private char NormalizeBackward(char symbol)
        {
            if (symbol != Symbols.CarriageReturn) return symbol;
            if (Source.Index < Source.Length && Source[Source.Index] == Symbols.LineFeed)
            {
                BackNative();
                return Symbols.Null;
            }

            return Symbols.LineFeed;
        }

        protected StringBuilder StringBuffer { get; private set; }

        public TextSource Source { get; }

        public ushort Line { get; private set; }
        public ushort Column { get; private set; }
        public int Position => Source.Index;
        protected char Current { get; private set; }

        public int InsertionPoint
        {
            get => Source.Index;
            protected set
            {
                var delta = Source.Index - value;
                while (delta > 0)
                {
                    BackNative();
                    delta--;
                }

                while (delta < 0)
                {
                    AdvanceNative();
                    delta++;
                }
            }
        }
    }
}