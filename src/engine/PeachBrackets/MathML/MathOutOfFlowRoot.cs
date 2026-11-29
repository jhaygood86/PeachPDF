using System.Collections.Generic;
using PeachDrawing.Core;

namespace PeachBrackets.MathML
{
    /// <summary>
    /// The root of the formula an absolutely positioned element of a formula is laid out in on its own: out of the flow, it is not part of its parent's layout and
    /// is sized by what it holds, as a box of its own. It reads its font and color from the formula it is in.
    /// </summary>
    internal sealed class MathOutOfFlowRoot(IMathSourceNode formula, IMathSourceNode element) : IMathSourceNode
    {
        public string Name => "math";

        public string? GetAttribute(string name) => null;

        public IEnumerable<KeyValuePair<string, string>> Attributes => [];

        public IEnumerable<IMathSourceNode> Children => [element];

        public string GetTextContent() => string.Empty;

        public PaintColor PaintColor => formula.PaintColor;

        public double FontSizePt => formula.FontSizePt;

        public Font GetFontAtSize(double sizePt) => formula.GetFontAtSize(sizePt);

        public Font? GetFontForCodepoint(double sizePt, System.Text.Rune codepoint) => formula.GetFontForCodepoint(sizePt, codepoint);
    }
}
