using System.Collections.Generic;

namespace PeachBrackets.Html.Dom
{
    /// <summary>
    /// What matching a box's rules says of the pseudo-elements it has: the names of the ones some rule's subject names, in the order the rules were matched. Matching does not
    /// make the boxes; whoever asked for the match does, from these (<see cref="CssData"/>'s gather), or compares them, or ignores them.
    /// </summary>
    internal sealed class PseudoMatchSink
    {
        /// <summary>The pseudo-elements matched since the names were last taken.</summary>
        internal List<string> Names { get; } = [];

        /// <summary>Whether the boxes are made from the names; false for a match that leaves the tree as it is.</summary>
        internal bool CreateBoxes { get; init; } = true;

        /// <summary>Where the names of the boxes that would be made (or marks that would be set) go instead, when the match is only compared.</summary>
        internal HashSet<string>? WouldCreate { get; init; }
    }
}
