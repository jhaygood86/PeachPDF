namespace PeachBrackets.Html.Dom
{
    internal partial class CssBox
    {
        /// <summary>
        /// The virtual child of its element this box was made for (<see cref="PeachBrackets.Dom.PseudoElement"/>), when the box is a pseudo-element's and the element cascade is
        /// what styles it: the style the box takes is the one the pseudo-element computes to. Null for every other box, and for a pseudo-element box the box cascade made.
        /// </summary>
        internal PeachBrackets.Dom.PseudoElement? PseudoSource { get => _rare?.PseudoSource; set { if (_rare is null) { if (value is null) return; _rare = new BoxRareState(); } _rare.PseudoSource = value; } }
    }
}
