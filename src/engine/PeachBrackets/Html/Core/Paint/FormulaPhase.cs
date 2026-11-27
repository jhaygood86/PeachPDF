namespace PeachBrackets.Html.Paint
{
    /// <summary>What the elements of a formula are painted with in one sweep over them (see <see cref="FragmentPainter.FormulaPhase"/>).</summary>
    internal enum FormulaPhase
    {
        /// <summary>Everything an element has: decoration, then content.</summary>
        Both,

        /// <summary>Only the decoration (backgrounds, borders, shadows) of each element, parents before their children.</summary>
        Decoration,

        /// <summary>Only what each element draws itself, over the decoration of every element.</summary>
        Content,
    }
}
