using PeachBrackets.Html.Dom;
using System.Collections.Generic;

namespace PeachBrackets.Dom;

public partial class Element
{
    /// <summary>
    /// The style the cascade gave the element before box generation adjusted it (a positioned box is blockified, an item of a flex or grid container is, a fixed box in
    /// containment becomes absolute, <c>display: contents</c> is resolved): what the element computes to, not what the box laid out is. Set by the cascade of the page's boxes
    /// each time they are made; read by nothing yet.
    /// </summary>
    internal ComputedStyle? CascadedStyle { get; set; }

    /// <summary>The same for the pseudo-elements the element has boxes for, by name (<c>before</c>, <c>after</c>, <c>marker</c>, <c>first-letter</c>, <c>placeholder</c>).</summary>
    internal Dictionary<string, ComputedStyle>? PseudoCascadedStyles { get; set; }

    /// <summary>
    /// Whether a rule that reads the interaction state (<c>:hover</c>, <c>:active</c>, <c>:focus</c> and the like) was among the candidates matching offered the element, whether or not it
    /// matched: what a change of that state can restyle. The same fact <c>CssBox.HasStatefulCandidates</c> keeps for a box.
    /// </summary>
    internal bool HasStatefulCandidates { get; private set; }

    /// <summary>Whether one of those rules reads state other than the element's own (a combinator, <c>:has()</c>, <c>:is()</c>...), so it can match differently when only another element's state changed.</summary>
    internal bool HasRelationalStatefulCandidates { get; private set; }

    internal void NoteStatefulCandidate(bool ownStateOnly)
    {
        HasStatefulCandidates = true;
        if (!ownStateOnly) HasRelationalStatefulCandidates = true;
    }
}
