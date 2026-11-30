using System.Threading;

namespace PeachBrackets.Html.Paint
{
    /// <summary>
    /// Whether what is painted now leaves out the images of another origin than the document's. A picture of an element drawn for a script may not show what the script could not
    /// read; the document itself, which is shown, loads and keeps those images, and the painters leave them out only while such a picture is drawn.
    /// </summary>
    internal static class CrossOriginPaint
    {
        /// <summary>True while a picture is drawn for a script.</summary>
        internal static readonly AsyncLocal<bool> Hide = new();

        /// <summary>Whether an image of another origin is left out of what is painted now.</summary>
        internal static bool Hiding => Hide.Value;
    }
}
