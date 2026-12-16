using PeachBrackets.Building;
using PeachBrackets.Html.Dom;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using DomElement = PeachBrackets.Dom.Element;

namespace PeachBrackets.Html.Parse
{
    internal sealed partial class DomParser
    {
        /// <summary>
        /// Styles the boxes of a declarative page from the elements of the DOM its builders kept beside them (<see cref="DeclarativeDom"/>), as the boxes of an HTML page are
        /// styled from theirs: by the element cascade, in its declarative form (no user-agent rules for the builders' generic boxes, no presentational hints, none of the two start rules of the HTML rendering
        /// section), so what a builder set is the element's <c>style</c> and what a style sheet says is matched against the element. A box inherits when its parent's style is
        /// final, which is what the cascade of a document means, and not when the builder made it. Of what the HTML cascade does to a box once its element's style is known
        /// only what a declarative page ever had is done: the current color, a relative font weight, and <c>display: contents</c> recorded for the splice that follows (a
        /// positioned box is blockified later, with the rest of the page).
        /// <para>
        /// An HTML fragment is the shadow tree of its host: its boxes are made from the DOM as an HTML page's are, the style sheets of the tree are collected from it, the tree is
        /// made the flat tree before anything is styled, and the boxes under the host are styled as an HTML document's are (the user-agent sheet and the rest, by the sheets of
        /// the tree each box is in), the light children in the slots by the page's own cascade.
        /// </para>
        /// </summary>
        /// <param name="container">the container the page is made for</param>
        /// <param name="root">the root box the builders made</param>
        /// <param name="dom">the DOM and what the builders recorded beside it</param>
        /// <param name="cssData">the page's style sheet, or the defaults when it has none (their rules for the user agent are not read)</param>
        /// <param name="media">the media the style sheet's conditions are read against</param>
        /// <param name="displayContentsShells">where an element with <c>display: contents</c> is recorded</param>
        internal static async ValueTask ApplyDeclarativeDom(HtmlContainerInt container, CssBox root, DeclarativeDom dom, CssData cssData, MediaQueryContext media, List<CssBox> displayContentsShells)
        {
            var valueParser = new CssValueParser(container.RenderContext);

            // The cascade finds the element of a box by the document, which the container lays out.
            dom.Document.LayoutContainer = container;
            dom.LinkBoxes();

            var parser = new DomParser(container.CssParser);
            var hostBoxes = new List<CssBox>();
            var layoutOptions = new LayoutTreeOptions { MathAsSource = !HtmlParser.ParseMathAsBoxes.Value };
            foreach (var host in dom.FragmentHosts)
            {
                var hostBox = host.Built!;
                hostBoxes.Add(hostBox);
                LayoutTreeBuilder.BuildShadow((DomElement)host.Node, hostBox, layoutOptions);

                // A slot is no element of the document's structure: what fills it, or its fallback, is the structure there (as the content of a slot was in the tree the fragment made before).
                await parser._cssParser.ParseStyleSheet(host.FragmentData!, "slot { -peachpdf-pdf-tag-type: none }");

                // No link element is loaded: there is nothing at this point to resolve a relative address against.
                var scopes = ShadowTrees.Roots(hostBox);
                foreach (var scope in scopes)
                    (scope.StyleData, _) = await parser.CascadeParseStyles(scope.Root, htmlContainer: null, host.FragmentData!, cssDataChanged: false);

                foreach (var data in scopes.Select(scope => scope.StyleData!).Distinct())
                    await CascadeApplyStyleFonts(data, container.RenderContext);
            }

            if (hostBoxes.Count > 0)
                ShadowTrees.Flatten(root);

            var cascade = new ElementCascade(container, valueParser, cssData, media, null) { DeclarativeUnstyledElements = dom.UnstyledElements };
            var savedCascade = ActiveElementCascade.Value;
            var savedDirection = DomElement.ResolveDirectionForMatching;
            var savedOverrides = DomElement.MatchingOverrides;
            ActiveElementCascade.Value = cascade;
            DomElement.ResolveDirectionForMatching = true;
            DomElement.MatchingOverrides = MatchingOverridesOf(container);
            try
            {
                AdoptDeclarativeStyle(valueParser, cascade, root, dom.Document.DocumentElement!, displayContentsShells);
                StyleDeclarativeBoxes(valueParser, cascade, hostBoxes, root, cssData, media, displayContentsShells);
            }
            finally
            {
                ActiveElementCascade.Value = savedCascade;
                DomElement.ResolveDirectionForMatching = savedDirection;
                DomElement.MatchingOverrides = savedOverrides;
            }

            dom.CompleteBoxes();

            foreach (var hostBox in hostBoxes)
            {
                var data = ShadowTrees.Roots(hostBox).FirstOrDefault()?.StyleData ?? cssData;
                EnsureListItemMarkers(valueParser, hostBox, data, media);
                ApplyFirstLetterPseudoElements(valueParser, hostBox, data, media);
            }

            dom.FragmentBoxes = hostBoxes;
        }

        /// <summary>
        /// The passes that make the boxes of an HTML fragment right (anonymous boxes, block in inline, tables, hidden contents...), which an HTML page's load runs over its whole tree. They run
        /// over the fragment's host once the page's own passes are done, in the order the load runs them.
        /// </summary>
        /// <param name="dom">the DOM of the page</param>
        internal static void CorrectDeclarativeFragments(DeclarativeDom dom)
        {
            foreach (var hostBox in dom.FragmentBoxes)
                RunCorrectionPasses(hostBox);
        }

        // Whether the box is the box of an element of the page's own tree (not of a shadow tree in it).
        private static bool IsPageElementBox(CssBox box) =>
            box.HtmlTag?.Node is { } element && element.OwnerDocument is { LayoutContainer: not null } && ShadowStyleMatching.TreeScopeOf(element) is null && box.TreeScope is null;

        private static void StyleDeclarativeBoxes(CssValueParser valueParser, ElementCascade cascade, List<CssBox> hostBoxes, CssBox box, CssData cssData, MediaQueryContext media, List<CssBox> displayContentsShells)
        {
            PeachBrackets.Utilities.StackGuard.Ensure();

            foreach (var child in box.Boxes)
            {
                if (IsPageElementBox(child))
                {
                    AdoptDeclarativeStyle(valueParser, cascade, child, child.HtmlTag!.Node!, displayContentsShells);
                    if (hostBoxes.Contains(child))
                    {
                        // The boxes of the flat tree under a host are the shadow tree's and the light children in its slots: styled as an HTML document's boxes are, by the sheets
                        // of the tree each is in (a light child is the page's own, and the cascade takes it from the page's DOM).
                        foreach (var inner in child.Boxes.ToArray())
                            CascadeApplyStyles(valueParser, inner, inner.TreeScope?.StyleData ?? cssData, media, null, displayContentsShells, cssData);
                    }
                    else
                    {
                        StyleDeclarativeBoxes(valueParser, cascade, hostBoxes, child, cssData, media, displayContentsShells);
                    }
                }
                else if (child is CssBoxMarker)
                {
                    child.InheritStyle();
                }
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
