using PeachBrackets.Building;
using PeachBrackets.Html.Dom;
using System.Collections.Generic;
using DomElement = PeachBrackets.Dom.Element;

namespace PeachBrackets.Html.Parse
{
    internal sealed partial class DomParser
    {
        /// <summary>
        /// Styles the boxes of a declarative page from the elements of the DOM its builders kept beside them (<see cref="DeclarativeDom"/>), as the boxes of an HTML page are
        /// styled from theirs: by the element cascade, in its declarative form (no user-agent rules, no presentational hints, none of the two start rules of the HTML rendering
        /// section), so what a builder set is the element's <c>style</c> and what a style sheet says is matched against the element. A box inherits when its parent's style is
        /// final, which is what the cascade of a document means, and not when the builder made it. Of what the HTML cascade does to a box once its element's style is known
        /// only what a declarative page ever had is done: the current color, a relative font weight, and <c>display: contents</c> recorded for the splice that follows (a
        /// positioned box is blockified later, with the rest of the page). The boxes of an HTML fragment went through a cascade of their own and are left as they are.
        /// </summary>
        /// <param name="container">the container the page is made for</param>
        /// <param name="root">the root box the builders made</param>
        /// <param name="dom">the DOM and what the builders recorded beside it</param>
        /// <param name="cssData">the page's style sheet, or the defaults when it has none (their rules for the user agent are not read)</param>
        /// <param name="media">the media the style sheet's conditions are read against</param>
        /// <param name="displayContentsShells">where an element with <c>display: contents</c> is recorded</param>
        /// <param name="hasStylesheet">whether the page was given a style sheet, which the boxes the DOM has no element for (the content a slot is filled with) are matched against
        /// as the builders' boxes always were</param>
        internal static void ApplyDeclarativeDom(HtmlContainerInt container, CssBox root, DeclarativeDom dom, CssData cssData, MediaQueryContext media, List<CssBox> displayContentsShells, bool hasStylesheet)
        {
            var valueParser = new CssValueParser(container.RenderContext);

            dom.LinkBoxes();

            var cascade = new ElementCascade(container, valueParser, cssData, media, null) { Declarative = true };
            AdoptDeclarativeStyle(valueParser, cascade, root, dom.Document.DocumentElement!, displayContentsShells);
            StyleDeclarativeBoxes(valueParser, cascade, dom, root, displayContentsShells);

            dom.CompleteBoxes();

            if (hasStylesheet)
                ApplyDeclarativeStylesheet(root, cssData, media, container.RenderContext, displayContentsShells, alreadyStyled: box => IsPageElementBox(dom, box) || box is CssBoxMarker);
        }

        // Whether the box is the box of an element of the page's DOM (an HTML fragment's boxes have elements of their own, in the document the fragment was parsed into).
        private static bool IsPageElementBox(DeclarativeDom dom, CssBox box) =>
            box.HtmlTag?.Node is { } element && ReferenceEquals(element.OwnerDocument, dom.Document);

        private static void StyleDeclarativeBoxes(CssValueParser valueParser, ElementCascade cascade, DeclarativeDom dom, CssBox box, List<CssBox> displayContentsShells)
        {
            PeachBrackets.Utilities.StackGuard.Ensure();

            foreach (var child in box.Boxes)
            {
                if (IsPageElementBox(dom, child))
                {
                    AdoptDeclarativeStyle(valueParser, cascade, child, child.HtmlTag!.Node!, displayContentsShells);
                    StyleDeclarativeBoxes(valueParser, cascade, dom, child, displayContentsShells);
                }
                else if (child is CssBoxMarker)
                {
                    child.InheritStyle();
                }

                // What is below a box that is no element of the page (an HTML fragment's boxes, what its slots are filled with) has the style it was given.
            }
        }

        // What AdoptElementStyle and FinishStyle give a box of the style its element computed to, less what a declarative page does not have (the pseudo-elements, the
        // blockification of a flex item, a fixed box in containment: the builders never made any of those).
        private static void AdoptDeclarativeStyle(CssValueParser valueParser, ElementCascade cascade, CssBox box, DomElement element, List<CssBox> displayContentsShells)
        {
            var style = cascade.CascadedStyleOf(element);
            box.AdoptComputedStyle(style);
            box.AdoptLogicalState(cascade.BuilderOf(element));
            (box.LineHeightDeclared, box.FontSizeDeclared, box.MathDepthDeclared) = cascade.DeclaredOf(element);
            RecordElementStyle(box, style);

            FinishInheritedStyle(valueParser, box);
            if (!ReferenceEquals(box.CustomProperties, box.ParentBox?.CustomProperties))
                box.ShareCustomProperties();

            box.ResolveLogicalProperties();
            ResolveDisplayContents(box, displayContentsShells);
        }
    }
}
