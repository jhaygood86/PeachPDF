using PeachBrackets.Css;
using PeachBrackets.Html.Dom;
using PeachBrackets.Html.Utils;
using System;
using System.Collections.Generic;
using System.Linq;
using DomElement = PeachBrackets.Dom.Element;

namespace PeachBrackets.Html.Parse
{
    /// <summary>
    /// The cascade run over the elements of a DOM, with no box: each element's style is made on a <see cref="StyleBuilder"/> that inherits from the builder of its parent in the flattened tree, from the rules that
    /// match the element itself (<see cref="CssData"/> matches elements as it matches boxes), the way <c>DomParser</c> makes the style of a box. It is the cascade the box tree is being moved onto: nothing
    /// reads its result yet, and <see cref="Verify"/> compares it, element by element, with the style the box cascade gave the element before box generation adjusted it.
    /// </summary>
    internal sealed class ElementCascade
    {
        private readonly CssValueParser _valueParser;
        private readonly CssData _documentData;
        private readonly MediaQueryContext _media;
        private readonly ContainerQuerySizes? _sizes;
        private readonly HtmlContainerInt _container;
        private readonly Dictionary<DomElement, StyleBuilder> _built = [];
        private readonly Dictionary<DomElement, (Dictionary<string, string?> Properties, Dictionary<string, string>? Custom)> _stepNine = [];

        internal ElementCascade(HtmlContainerInt container, CssData documentData, ContainerQuerySizes? sizes)
        {
            _container = container;
            _documentData = documentData;
            _sizes = sizes;
            _media = MediaQueryContext.FromContainer(container, container.Media);
            _valueParser = new CssValueParser(container.RenderContext);
        }

        // The element side of DomParser.ResolveAutoDirectionality: an element in the "auto" directionality state is given the direction of its first strong character, which the
        // user-agent sheet's [dir] rules and :dir() read as its dir attribute while the cascade matches (Element.SelectorAttribute). Parent first, as the box tree's pre-pass goes.
        private void ResolveAutoDirectionality(PeachBrackets.Dom.Node node)
        {
            foreach (var child in node.ChildNodes)
            {
                if (child is not DomElement element)
                    continue;

                element.ResolvedDirection = null;
                if (DomParser.NeedsAutoDirectionalityResolution(TagOf(element)))
                    element.ResolvedDirection = BidiDirectionalityResolver.FindFirstStrongDirection(element) ?? Keywords.Ltr;

                if (element.AttachedShadowRoot is { } shadow)
                    ResolveAutoDirectionality(shadow);

                ResolveAutoDirectionality(element);
            }
        }

        // The parent an element's box has in the flattened tree: the slot it is assigned to, else the host when its parent is a shadow root.
        private static DomElement? FlatParent(DomElement element) =>
            element.AssignedSlot ?? (element.ParentNode is PeachBrackets.Dom.ShadowRoot root ? root.Host : element.ParentNode as DomElement);

        private static HtmlTag TagOf(DomElement element)
        {
            Dictionary<string, string>? attributes = null;
            if (element.Attributes.Count > 0)
            {
                attributes = new Dictionary<string, string>(element.Attributes.Count, StringComparer.OrdinalIgnoreCase);
                foreach (var attribute in element.Attributes)
                    attributes.TryAdd(attribute.Name, attribute.Value);
            }

            return new HtmlTag(element.LocalName, element.IsHtmlElement && HtmlUtils.IsSingleTag(element.LocalName.ToLowerInvariant()), attributes) { Node = element };
        }

        /// <summary>The style the element computes to, made on first ask: its parent's first, as the cascade goes top-down.</summary>
        internal StyleBuilder StyleOf(DomElement element)
        {
            if (_built.TryGetValue(element, out var known))
                return known;

            var parent = FlatParent(element) is { } flat ? StyleOf(flat) : null;
            var builder = new StyleBuilder(_container, parent, element, TagOf(element), !element.IsHtmlElement);
            DomParser.StartStyle(_valueParser, builder);

            var scope = ShadowStyleMatching.TreeScopeOf(element);
            var data = scope?.StyleData ?? _documentData;
            var uaRules = data.GetUserAgentStyleRules(_media, element, _sizes);
            var (authorNormal, authorImportant) = data.GetAuthorStyleRulesForCascade(_media, element, _sizes);
            if (element.AttachedShadowRoot is not null || element.AssignedSlot is not null || scope is not null)
                (authorNormal, authorImportant) = DomParser.AddShadowRulesOfElement(_media, element, _documentData, _sizes, authorNormal, authorImportant);

            DomParser.ApplyDeclarations(_valueParser, builder, data, uaRules, authorNormal, authorImportant, new PendingVarMap());

            _stepNine[element] = (CssUtils.SnapshotProperties(builder), CssUtils.SnapshotCustomProperties(builder));

            // What a child inherits is what is left once the current color, a relative font weight and the declared line-height are settled.
            DomParser.FinishInheritedStyle(_valueParser, builder);
            _built[element] = builder;
            return builder;
        }

        /// <summary>
        /// Makes the style of every element of <paramref name="document"/> that a box was made for, and says where it differs from the style the box cascade gave it.
        /// Each difference is one line; an empty list means the two cascades agree on every element.
        /// </summary>
        internal static (List<string> Differences, int Compared) Verify(HtmlContainerInt container, PeachBrackets.Dom.Document document)
        {
            var cascade = new ElementCascade(container, container.CssData!, container.PreviousPassContainerSizes);
            var differences = new List<string>();
            var compared = 0;
            cascade.ResolveAutoDirectionality(document);
            var saved = DomElement.ResolveDirectionForMatching;
            DomElement.ResolveDirectionForMatching = true;
            try
            {

            foreach (var element in ElementsOf(document))
            {
                if (element.CascadedStyle is null || ContainerQueryMatcher.StyleOf(element) is not { } onBox)
                    continue;

                cascade.StyleOf(element);
                var (properties, custom) = cascade._stepNine[element];
                var expected = CssUtils.SnapshotProperties(onBox);
                var expectedCustom = CssUtils.SnapshotCustomProperties(onBox);
                // A logical longhand is kept on the box and turned into the physical one after the cascade (ResolveLogicalProperties), so the box's record of it is empty and the element's is not: the physical ones are the comparison.
                var differing = expected.Where(entry => !IsLogical(entry.Key) && (!properties.TryGetValue(entry.Key, out var other) || other != entry.Value))
                    .Select(entry => $"{entry.Key}: box '{entry.Value}' element '{(properties.TryGetValue(entry.Key, out var v) ? v : null)}'").ToList();
                if ((expectedCustom?.Count ?? 0) != (custom?.Count ?? 0) || (expectedCustom is not null && expectedCustom.Any(entry => custom is null || !custom.TryGetValue(entry.Key, out var other) || other != entry.Value)))
                    differing.Add("custom properties");

                compared++;
                if (differing.Count > 0)
                    differences.Add($"<{element.LocalName}{(element.Id.Length > 0 ? "#" + element.Id : string.Empty)}>: {string.Join("; ", differing.Take(6))}");
            }

            }
            finally
            {
                DomElement.ResolveDirectionForMatching = saved;
            }

            return (differences, compared);
        }

        private static readonly System.Text.RegularExpressions.Regex LogicalName = new(@"(^|-)(inline|block)(-|$)|(^|-)(start|end)-(start|end)(-|$)", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

        private static bool IsLogical(string name) => LogicalName.IsMatch(name);

        // Every element of a document, in tree order, shadow trees included, template contents not (no box is made of them).
        private static IEnumerable<DomElement> ElementsOf(PeachBrackets.Dom.Node root)
        {
            foreach (var child in root.ChildNodes)
            {
                if (child is not DomElement element)
                    continue;

                yield return element;

                if (element.AttachedShadowRoot is { } shadow)
                {
                    foreach (var inner in ElementsOf(shadow))
                        yield return inner;
                }

                foreach (var inner in ElementsOf(element))
                    yield return inner;
            }
        }
    }
}
