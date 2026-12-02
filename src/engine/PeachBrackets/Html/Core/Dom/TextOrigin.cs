using DomText = PeachBrackets.Dom.Text;

namespace PeachBrackets.Html.Dom
{
    /// <summary>
    /// Where the text of a text box came from in the DOM: the DOM text node it was made of, and where in that node's data the box's text starts. Loading
    /// shortens a box's text from the front (the leading white space of a run that continued from the box before, the first letter a <c>::first-letter</c> box took), so
    /// the box's text is <c>Node.Data.Substring(Offset, Text.Length)</c> and an edit of the box is the same edit of the node. Boxes made of more than one node (a script
    /// put two text nodes side by side) read the data of them joined; <see cref="Count"/> says how many follow each other.
    /// </summary>
    internal sealed class TextOrigin(DomText node)
    {
        /// <summary>The first node the text was made of.</summary>
        public DomText Node { get; set; } = node;

        /// <summary>How many consecutive text nodes it was made of.</summary>
        public int Count { get; set; } = 1;

        /// <summary>The index in the data (of the nodes, joined) where the box's text starts.</summary>
        public int Offset { get; set; }
    }
}
