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
    /// match the element itself. The boxes of the elements (and of their pseudo-elements) adopt these styles and add to them only what box generation makes of a box (<c>DomParser.FinishStyle</c>); a text or
    /// anonymous box has no element and inherits from its parent box.
    /// </summary>
    internal sealed partial class ElementCascade
    {
        private readonly CssValueParser _valueParser;
        private readonly CssData _documentData;
        private readonly MediaQueryContext _media;
        private readonly ContainerQuerySizes? _sizes;
        private readonly HtmlContainerInt _container;
        private readonly Dictionary<DomElement, StyleBuilder> _built = [];

        /// <summary>
        /// Whether the cascade is that of a declarative page (a document built in code, see <c>DeclarativeDom</c>): no user-agent rules, no presentational hints, and none of the
        /// two start rules of the HTML rendering section. What the page's builders set, and the style sheet it was given, are all that styles an element of the page's own
        /// tree; the elements of a shadow tree in it (an HTML fragment) are styled as in an HTML document.
        /// </summary>
        internal bool Declarative { get; init; }

        private readonly Dictionary<DomElement, ComputedStyle> _cascaded = [];
        private readonly Dictionary<DomElement, (bool LineHeight, bool FontSize, bool MathDepth)> _declared = [];
        private readonly HashSet<PeachBrackets.Dom.Document> _prepared = [];

        internal ElementCascade(HtmlContainerInt container, CssData documentData, ContainerQuerySizes? sizes)
            : this(container, new CssValueParser(container.RenderContext), documentData, MediaQueryContext.FromContainer(container, container.Media), sizes)
        {
        }

        internal ElementCascade(HtmlContainerInt container, CssValueParser valueParser, CssData documentData, MediaQueryContext media, ContainerQuerySizes? sizes)
        {
            _container = container;
            _documentData = documentData;
            _sizes = sizes;
            _media = media;
            _valueParser = valueParser;
        }

        /// <summary>Whether the box cascade may take the style of <paramref name="box"/> from this one: the box is the box of an element of the document the boxes were made from (or of a pseudo-element of one, which has its virtual child).</summary>
        internal bool CanStyle(CssBox box) =>
            (box.IsPseudoElement ? box.PseudoSource?.Originating : box.HtmlTag?.Node) is { } element && ReferenceEquals(element.OwnerDocument?.LayoutContainer, _container);

        /// <summary>The style the element computes to before box generation adjusts it (what the cascade's step 9 leaves), made on first ask.</summary>
        internal ComputedStyle CascadedStyleOf(DomElement element)
        {
            StyleOf(element);
            return _cascaded[element];
        }

        /// <summary>Which of the properties the cascade settles after the declarations (the line-height, the font size, the math depth) a declaration of the element itself set, as step 9 left them.</summary>
        internal (bool LineHeight, bool FontSize, bool MathDepth) DeclaredOf(DomElement element) => _declared[element];

        /// <summary>The builder the element's style was made on, which also holds what is kept beside a style (the logical-property declarations).</summary>
        internal StyleBuilder BuilderOf(DomElement element) => _built[element];

        /// <summary>Whether a declaration of the element used <c>sibling-index()</c> or <c>sibling-count()</c>.</summary>
        internal bool UsesSiblingPositionOf(DomElement element) => _built.TryGetValue(element, out var builder) && builder.UsesSiblingPosition;

        // The element side of DomParser.ResolveAutoDirectionality: an element in the "auto" directionality state is given the direction of its first strong character, which the
        // user-agent sheet's [dir] rules and :dir() read as its dir attribute while the cascade matches (Element.SelectorAttribute). Parent first, as the box tree's pre-pass goes.
        private void ResolveAutoDirectionality(PeachBrackets.Dom.Node node)
        {
            foreach (var child in node.ChildNodes)
            {
                if (child is not DomElement element)
                    continue;

                element.ResolvedDirection = null;
                if (DomParser.NeedsAutoDirectionalityResolution(TagOf(_container, element)))
                    element.ResolvedDirection = BidiDirectionalityResolver.FindFirstStrongDirection(element) ?? Keywords.Ltr;

                if (element.AttachedShadowRoot is { } shadow)
                    ResolveAutoDirectionality(shadow);

                ResolveAutoDirectionality(element);
            }
        }

        // The parent an element's box has in the flattened tree: the slot it is assigned to, else the host when its parent is a shadow root.
        private static DomElement? FlatParent(DomElement element) =>
            element.AssignedSlot ?? (element.ParentNode is PeachBrackets.Dom.ShadowRoot root ? root.Host : element.ParentNode as DomElement);

        private static HtmlTag TagOf(HtmlContainerInt container, DomElement element)
        {
            Dictionary<string, string>? attributes = null;
            if (element.Attributes.Count > 0)
            {
                attributes = new Dictionary<string, string>(element.Attributes.Count, StringComparer.OrdinalIgnoreCase);
                foreach (var attribute in element.Attributes)
                    attributes.TryAdd(attribute.Name, attribute.Value);
            }

            // A canvas that stands in for an OffscreenCanvas is laid out at the size of its bitmap, whatever its attributes say (as the box tree's tag is made).
            if (container.PlaceholderSizeOf is { } sizeOf && element is { IsHtmlElement: true, LocalName: "canvas" } && sizeOf(element) is { } size)
            {
                attributes ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                attributes["width"] = size.Width.ToString("0", System.Globalization.CultureInfo.InvariantCulture);
                attributes["height"] = size.Height.ToString("0", System.Globalization.CultureInfo.InvariantCulture);
            }

            if (DomElement.MatchingOverrides is { } overrides && overrides.TryGetValue(element, out var changes))
            {
                attributes ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var (name, value) in changes)
                {
                    if (value is null) attributes.Remove(name);
                    else attributes[name] = value;
                }
            }

            return new HtmlTag(element.LocalName, attributes) { Node = element };
        }

        private StyleBuilder? _root;

        // What the root element inherits from: the style of the document itself, which the box tree has as the style of the anonymous box above the <html> box (every property at its initial value).
        private StyleBuilder RootOf(PeachBrackets.Dom.Document document)
        {
            if (_root is null)
            {
                _root = new StyleBuilder(_container, null, document, null, false);
                DomParser.StartStyle(_valueParser, _root);
            }

            return _root;
        }

        /// <summary>
        /// Gives the elements of the boxes above <paramref name="box"/> the styles those boxes have, as what the element inherits from: a cascade that starts at one box (a restyle in place) did not make them,
        /// and the box cascade inherits from the parent box as it stands.
        /// </summary>
        internal void SeedAncestorsOf(CssBox box, bool includeSelf = false)
        {
            var ancestors = new List<CssBox>();
            for (var ancestor = includeSelf ? box : box.ParentBox; ancestor is not null; ancestor = ancestor.ParentBox)
            {
                if (ancestor.HtmlTag?.Node is not null)
                    ancestors.Add(ancestor);
            }

            StyleBuilder? parent = null;
            for (var i = ancestors.Count - 1; i >= 0; i--)
            {
                var element = ancestors[i].HtmlTag!.Node!;
                if (_built.TryGetValue(element, out var known))
                {
                    parent = known;
                    continue;
                }

                if (element.OwnerDocument is { } document && _prepared.Add(document))
                    ResolveAutoDirectionality(document);

                var seeded = new StyleBuilder(_container, parent ?? RootOf(element.OwnerDocument!), element, TagOf(_container, element), !element.IsHtmlElement);
                seeded.AdoptComputedStyle(ancestors[i].ComputedStyle);
                _built[element] = seeded;
                parent = seeded;
            }
        }

        /// <summary>The style the element computes to, made on first ask: its parent's first, as the cascade goes top-down.</summary>
        internal StyleBuilder StyleOf(DomElement element)
        {
            if (_built.TryGetValue(element, out var known))
                return known;

            if (element.OwnerDocument is { } document && _prepared.Add(document))
                ResolveAutoDirectionality(document);

            element.PseudoElements = null;
            var parent = FlatParent(element) is { } flat ? StyleOf(flat) : RootOf(element.OwnerDocument!);
            var builder = new StyleBuilder(_container, parent, element, TagOf(_container, element), !element.IsHtmlElement);
            // The declarative form is the page's own: an HTML fragment of the page is a shadow tree, whose elements are styled as an HTML document's are.
            var scope = ShadowStyleMatching.TreeScopeOf(element);
            var declarative = Declarative && scope is null;
            DomParser.StartStyle(_valueParser, builder, htmlRules: !declarative);

            var data = scope?.StyleData ?? _documentData;
            var uaRules = declarative ? [] : data.GetUserAgentStyleRules(_media, element, _sizes);
            var (authorNormal, authorImportant) = data.GetAuthorStyleRulesForCascade(_media, element, _sizes);
            if (element.AttachedShadowRoot is not null || element.AssignedSlot is not null || scope is not null)
                (authorNormal, authorImportant) = DomParser.AddShadowRulesOfElement(_media, element, _documentData, _sizes, authorNormal, authorImportant);

            DomParser.ApplyDeclarations(_valueParser, builder, data, uaRules, authorNormal, authorImportant, new PendingVarMap(), presentationalHints: !declarative);

            _cascaded[element] = builder.ComputedStyle;
            _declared[element] = (builder.LineHeightDeclared, builder.FontSizeDeclared, builder.MathDepthDeclared);

            // What a child inherits is what is left once the current color, a relative font weight and the declared line-height are settled.
            DomParser.FinishInheritedStyle(_valueParser, builder);
            _built[element] = builder;
            return builder;
        }
    }
}
