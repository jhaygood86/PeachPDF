using PeachBrackets.Building;
using PeachBrackets.Html.Dom;
using System.Collections.Generic;
using DomElement = PeachBrackets.Dom.Element;

namespace PeachBrackets.Html.Parse
{
    internal sealed partial class DomParser
    {
        /// <summary>
        /// Styles the boxes made from the DOM of a declarative page (<see cref="DeclarativeDom"/>) as the page's builders styled the boxes they made: no user-agent rules,
        /// no presentational hints, and of what the HTML cascade does to a box once its element's style is known only what a declarative page ever had (the current color and
        /// a relative font weight, <c>display: contents</c> recorded for the splice that follows, and, later in <see cref="HtmlContainerInt"/>, a positioned box blockified).
        /// A run of text, which no rule reaches, inherits from the box above it as it did when the builder made it.
        /// </summary>
        /// <param name="container">the container the page is made for</param>
        /// <param name="root">the root box <see cref="LayoutTreeBuilder"/> made of the DOM</param>
        /// <param name="dom">the DOM and what the builders recorded beside it</param>
        /// <param name="cssData">the page's style sheet, or the defaults when it has none (their rules for the user agent are not read)</param>
        /// <param name="media">the media the style sheet's conditions are read against</param>
        /// <param name="displayContentsShells">where an element with <c>display: contents</c> is recorded</param>
        /// <param name="hasStylesheet">whether the page was given a style sheet, which the boxes of its HTML fragments are then matched against as the builders' boxes were</param>
        internal static void ApplyDeclarativeDom(HtmlContainerInt container, CssBox root, DeclarativeDom dom, CssData cssData, MediaQueryContext media, List<CssBox> displayContentsShells, bool hasStylesheet)
        {
            var valueParser = new CssValueParser(container.RenderContext);

            // What the builders set that is not style (a section's id, a bookmark, a picture) and the direction a page left to its first strong character, which the
            // cascade reads as the element's own declaration.
            dom.PrepareBoxes(root);

            var cascade = new ElementCascade(container, valueParser, cssData, media, null) { Declarative = true };
            var rootElement = dom.Document.DocumentElement!;
            AdoptDeclarativeStyle(valueParser, cascade, root, rootElement, displayContentsShells);
            StyleDeclarativeBoxes(valueParser, cascade, root, displayContentsShells);

            // What needs the styled boxes: a list item's marker, the boxes of an HTML fragment, which went through a cascade of their own.
            dom.CompleteBoxes(root);
            if (hasStylesheet)
            {
                foreach (var graft in dom.GraftedFragments)
                    ApplyDeclarativeStylesheet(graft, cssData, media, container.RenderContext, displayContentsShells);
            }
        }

        private static void StyleDeclarativeBoxes(CssValueParser valueParser, ElementCascade cascade, CssBox box, List<CssBox> displayContentsShells)
        {
            PeachBrackets.Utilities.StackGuard.Ensure();

            foreach (var child in box.Boxes)
            {
                if (child.HtmlTag?.Node is { } element)
                    AdoptDeclarativeStyle(valueParser, cascade, child, element, displayContentsShells);
                else
                    child.InheritStyle();

                StyleDeclarativeBoxes(valueParser, cascade, child, displayContentsShells);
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
