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
        /// The elements of a declarative page that take no user-agent rules (a document built in code, see <c>DeclarativeDom.UnstyledElements</c>), or null for a cascade of any other document.
        /// In a declarative page's own tree there are no presentational hints and none of the two start rules of the HTML rendering section, and these elements take no
        /// user-agent rules; its other elements take the default sheet. The elements of a shadow tree in it (an HTML fragment) are styled as in an HTML document.
        /// </summary>
        internal IReadOnlySet<DomElement>? DeclarativeUnstyledElements { get; init; }

        private readonly Dictionary<DomElement, (ComputedStyle Style, bool LineHeight, bool FontSize, bool MathDepth)> _cascaded = [];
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
            return _cascaded[element].Style;
        }

        /// <summary>Which of the properties the cascade settles after the declarations (the line-height, the font size, the math depth) a declaration of the element itself set, as step 9 left them.</summary>
        internal (bool LineHeight, bool FontSize, bool MathDepth) DeclaredOf(DomElement element)
        {
            var state = _cascaded[element];
            return (state.LineHeight, state.FontSize, state.MathDepth);
        }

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
                // Only an element with a dir attribute, or a <bdi>, can be in the auto state: the others are not given a tag (a dictionary of their attributes) to find that out.
                if ((DomElement.MatchingOverrides is not null || element.LocalName.Equals("bdi", StringComparison.OrdinalIgnoreCase) || HasDirAttribute(element))
                    && DomParser.NeedsAutoDirectionalityResolution(TagOf(_container, element)))
                    element.ResolvedDirection = BidiDirectionalityResolver.FindFirstStrongDirection(element) ?? Keywords.Ltr;

                if (element.AttachedShadowRoot is { } shadow)
                    ResolveAutoDirectionality(shadow);

                ResolveAutoDirectionality(element);
            }
        }

        private static bool HasDirAttribute(DomElement element)
        {
            var own = element.AttributeList;
            for (var i = 0; i < own.Count; i++)
                if (own[i].Name.Equals("dir", StringComparison.OrdinalIgnoreCase))
                    return true;

            return false;
        }

        // The parent an element's box has in the flattened tree: the slot it is assigned to, else the host when its parent is a shadow root.
        private static DomElement? FlatParent(DomElement element) =>
            element.AssignedSlot ?? (element.ParentNode is PeachBrackets.Dom.ShadowRoot root ? root.Host : element.ParentNode as DomElement);

        private static HtmlTag TagOf(HtmlContainerInt container, DomElement element)
        {
            Dictionary<string, string>? attributes = null;
            var own = element.AttributeList;
            if (own.Count > 0)
            {
                attributes = new Dictionary<string, string>(own.Count, StringComparer.OrdinalIgnoreCase);
                for (var i = 0; i < own.Count; i++)
                    attributes.TryAdd(own[i].Name, own[i].Value);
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

        // The map of deferred var() declarations is one element's alone; most have none, so one is kept and cleared for the next element.
        private PendingVarMap? _spareVarMap;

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
            var declarative = DeclarativeUnstyledElements is not null && scope is null;

            // The next element under the same parent with the same tag and attributes - the next cell of a row, the next row of a body - is usually given the same style by the same rules.
            var sibling = scope is null && !declarative ? SiblingFor(element, parent, _documentData) : null;
            if (sibling is { Result: { } shared })
            {
                AdoptSibling(element, builder, sibling, shared);
                return builder;
            }

            DomParser.StartStyle(_valueParser, builder, htmlRules: !declarative);

            var data = scope?.StyleData ?? _documentData;
            var uaRules = declarative && DeclarativeUnstyledElements!.Contains(element) ? [] : data.GetUserAgentStyleRules(_media, element, _sizes);
            var (authorNormal, authorImportant) = data.GetAuthorStyleRulesForCascade(_media, element, _sizes);
            if (element.AttachedShadowRoot is not null || element.AssignedSlot is not null || scope is not null)
                (authorNormal, authorImportant) = DomParser.AddShadowRulesOfElement(_media, element, _documentData, _sizes, authorNormal, authorImportant);
            var pending = _spareVarMap ?? new PendingVarMap();
            _spareVarMap = null;
            DomParser.ApplyDeclarations(_valueParser, builder, data, uaRules, authorNormal, authorImportant, pending, presentationalHints: !declarative);
            pending.Reset();
            _spareVarMap = pending;

            _cascaded[element] = (builder.ComputedStyle, builder.LineHeightDeclared, builder.FontSizeDeclared, builder.MathDepthDeclared);

            // What a child inherits is what is left once the current color, a relative font weight and the declared line-height are settled.
            DomParser.FinishInheritedStyle(_valueParser, builder);
            _built[element] = builder;

            if (sibling is { Eligible: true, Result: null } && ReferenceEquals(sibling.First, element) && !builder.UsesSiblingPosition
                && builder.CustomProperties is not { Count: > 0 } && PseudoElementsAreShareable(element))
            {
                sibling.Result = builder;
                sibling.StatefulCandidates = element.HasStatefulCandidates;
                sibling.RelationalStatefulCandidates = element.HasRelationalStatefulCandidates;
                sibling.PseudoElementNames = element.PseudoElements is { Count: > 0 } pseudos ? [.. pseudos.Select(p => p.Name)] : null;
            }

            return builder;
        }

        // ---- Style sharing between siblings ----

        // A parent with this many different kinds of child is not a table row or a list; stop looking rather than scan.
        private const int SiblingKindLimit = 8;

        private readonly Dictionary<StyleBuilder, List<SiblingKind>> _siblingKinds = [];
        private readonly Dictionary<PeachBrackets.Css.ISelector, CssData.SharingFacts> _sharingFacts = new(ReferenceEqualityComparer.Instance);

        /// <summary>Makes every element take its own cascade, as before siblings could share a style. For tests that check the two agree.</summary>
        internal static readonly System.Threading.AsyncLocal<bool> DisableSiblingStyleSharing = new();

        /// <summary>The first element of a tag and attributes under a parent, and the style it ended up with once that is worth sharing.</summary>
        private sealed class SiblingKind(DomElement first, bool eligible)
        {
            internal DomElement First { get; } = first;

            internal bool Eligible { get; } = eligible;

            internal StyleBuilder? Result { get; set; }

            internal bool StatefulCandidates { get; set; }

            /// <summary>The pseudo-elements the first has, which every sibling the same rules reach has too.</summary>
            internal string[]? PseudoElementNames { get; set; }

            internal bool RelationalStatefulCandidates { get; set; }
        }

        // Whether two elements are the same one as far as a rule can tell: the same tag and the same attributes with the same values.
        private static bool SameSignature(DomElement a, DomElement b)
        {
            if (!string.Equals(a.LocalName, b.LocalName, StringComparison.Ordinal) || !string.Equals(a.NamespaceURI, b.NamespaceURI, StringComparison.Ordinal)) return false;

            var mine = a.AttributeList;
            var theirs = b.AttributeList;
            if (mine.Count != theirs.Count) return false;

            for (var i = 0; i < mine.Count; i++)
            {
                var attribute = mine[i];
                var found = false;
                for (var j = 0; j < theirs.Count; j++)
                {
                    var other = theirs[j];
                    if (other.NamespaceURI == attribute.NamespaceURI && other.LocalName == attribute.LocalName)
                    {
                        if (!string.Equals(attribute.Value, other.Value, StringComparison.Ordinal)) return false;
                        found = true;
                        break;
                    }
                }

                if (!found) return false;
            }

            return true;
        }

        /// <summary>The kind of sibling the element is under its parent (made when it is the first of its kind), or null when its cascade cannot be shared.</summary>
        private SiblingKind? SiblingFor(DomElement element, StyleBuilder parent, CssData data)
        {
            if (!element.IsHtmlElement || element.AttachedShadowRoot is not null || element.AssignedSlot is not null || element.ResolvedDirection is not null
                || element.ParentNode is not { ChildNodes.Count: > 1 } || element.ParentNode is PeachBrackets.Dom.ShadowRoot
                || parent.CustomProperties is { Count: > 0 }
                || _container.AnimationProgress is not null || _container.LiveOverridesActive
                || DomElement.MatchingOverrides is { } overrides && overrides.ContainsKey(element)
                || DisableSiblingStyleSharing.Value)
                return null;

            if (!_siblingKinds.TryGetValue(parent, out var kinds))
                _siblingKinds[parent] = kinds = [];

            foreach (var kind in kinds)
            {
                if (SameSignature(kind.First, element)) return kind;
            }

            if (kinds.Count >= SiblingKindLimit) return null;

            var made = new SiblingKind(element, data.CanShareStyleAmongSiblings(element, _sharingFacts, _container));
            kinds.Add(made);
            return made;
        }

        // A pseudo-element no rule can have made its own box for (the ::before, ::after, ::marker and ::first-letter boxes are what the box-creating check keeps siblings from sharing) is only a name
        // on the element, which a sibling the same rules reach has too.
        private static bool PseudoElementsAreShareable(DomElement element)
        {
            if (element.PseudoElements is not { Count: > 0 } pseudos) return true;

            foreach (var pseudo in pseudos)
            {
                if (pseudo.HasStatefulCandidates || pseudo.Name is PseudoElementNames.Before or PseudoElementNames.After or PseudoElementNames.Marker or PseudoElementNames.FirstLetter)
                    return false;
            }

            return true;
        }

        private void AdoptSibling(DomElement element, StyleBuilder builder, SiblingKind kind, StyleBuilder first)
        {
            _cascaded[element] = _cascaded[kind.First];
            builder.AdoptComputedStyle(first.ComputedStyle);
            builder.AdoptLogicalState(first);
            (builder.LineHeightDeclared, builder.FontSizeDeclared, builder.MathDepthDeclared) = (first.LineHeightDeclared, first.FontSizeDeclared, first.MathDepthDeclared);
            if (kind.StatefulCandidates) element.NoteStatefulCandidate(!kind.RelationalStatefulCandidates);
            if (kind.PseudoElementNames is { } names)
            {
                foreach (var name in names)
                    element.AddPseudoElement(name);
            }

            _built[element] = builder;
        }
    }
}
