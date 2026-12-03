using System.Collections.Generic;

namespace PeachBrackets.Css
{
    internal interface IFontFaceRule : IRule, IProperties
    {
        string Family { get; set; }
        string Source { get; set; }

        /// <summary>The tokens of the <c>src</c> descriptor as declared (what <see cref="Source"/> is the text of), or null when there is none; read without making the text of a data: font.</summary>
        IReadOnlyList<Token>? SourceTokens { get; }
        string Style { get; set; }
        string Weight { get; set; }
        string Stretch { get; set; }
        string Range { get; set; }
        string Variant { get; set; }
        string Features { get; set; }
    }
}