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
}
