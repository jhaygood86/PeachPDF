using PeachBrackets.Html.Dom;
using PeachDrawing.Core;
using System;

namespace PeachBrackets.Html.Updates
{
    /// <summary>
    /// What the pointer queries need to know of an element of a formula beyond its fragment (the elements are fragments of the formula's, found by the ordinary descent).
    /// </summary>
    internal static class FormulaHitTest
    {
        /// <summary>Whether the element is one that holds text of its own, which is where a text cursor belongs.</summary>
        public static bool IsToken(CssBox element) => element.HtmlTag?.Name is "mi" or "mo" or "mn" or "mtext" or "ms";
    }
}
