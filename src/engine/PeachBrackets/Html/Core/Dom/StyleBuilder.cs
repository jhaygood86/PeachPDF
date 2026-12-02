using System;
using System.Collections.Generic;

namespace PeachBrackets.Html.Dom
{
    /// <summary>
    /// A <see cref="StyleCarrier"/> that holds the style of one element and nothing of a box: no children, no geometry, no layout. The cascade's writing phases
    /// (<c>DomParser.StartStyle</c>, <c>DomParser.ApplyDeclarations</c>) run on it as they do on a <see cref="CssBox"/>, which is what lets an element's style be made
    /// without making the box that will be laid out by it. What a box answers from layout (a container's size, whether a block split an inline) it answers as an
    /// element with no layout would: nothing known, and a measure that waits for layout.
    /// </summary>
    internal sealed class StyleBuilder : StyleCarrier
    {
        private readonly DerivedStyle _derivedStyle;
        private readonly StyleBuilder? _parent;
        private readonly ICssDomNode _node;
        private readonly HtmlTag? _tag;
        private readonly bool _inForeignContent;
        private HtmlContainerInt? _container;

        /// <summary>Makes the builder for an element.</summary>
        /// <param name="container">the document the element is in</param>
        /// <param name="parent">the builder of the element's parent, whose style is inherited, or null for a root</param>
        /// <param name="node">the element, as the selector and <c>var()</c> code see an element</param>
        /// <param name="tag">the element's source tag, or null for a style that is no element's</param>
        /// <param name="inForeignContent">whether the element is inside SVG or MathML content</param>
        internal StyleBuilder(HtmlContainerInt? container, StyleBuilder? parent, ICssDomNode node, HtmlTag? tag, bool inForeignContent)
        {
            _container = container;
            _parent = parent;
            _node = node;
            _tag = tag;
            _inForeignContent = inForeignContent;
            _derivedStyle = new DerivedStyle(this);
        }

        /// <inheritdoc/>
        public override HtmlContainerInt? HtmlContainer
        {
            get => _container ?? _parent?.HtmlContainer;
            set => _container = value;
        }

        /// <inheritdoc/>
        internal override StyleTransitionCache? Transitions => HtmlContainer?.StyleTransitions;

        /// <inheritdoc/>
        internal override DerivedStyle? Derived => _derivedStyle;

        /// <inheritdoc/>
        internal override DerivedStyle DerivedStyle => _derivedStyle;

        /// <inheritdoc/>
        internal override StyleCarrier? ParentCarrier => _parent;

        /// <summary>The element, pseudo-element or document this style is made for.</summary>
        internal ICssDomNode Source => _node;

        /// <inheritdoc/>
        internal override ICssDomNode SelectorNode => _view ??= new BuilderNode(this, _node);

        private ICssDomNode? _view;

        /// <inheritdoc/>
        internal override HtmlTag? ElementTag => _tag;

        /// <inheritdoc/>
        internal override bool InForeignContent => _inForeignContent;

        /// <inheritdoc/>
        internal override bool HasElement => _tag is not null;

        /// <inheritdoc/>
        internal override bool IsFormulaBox => _node is PeachBrackets.Dom.Element { LocalName: "math" } math && math.NamespaceURI == PeachBrackets.Dom.Namespaces.MathMl;

        /// <inheritdoc/>
        internal override string? Language
        {
            get
            {
                var own = _node.GetAttribute("lang");
                return !string.IsNullOrEmpty(own) ? own : _parent?.Language ?? HtmlContainer?.DocumentLanguage;
            }
        }

        /// <inheritdoc/>
        internal override bool IsInlineBoxSplitByBlock { get; set; }

        /// <inheritdoc/>
        internal override (double? WidthPt, double? HeightPt, double? InlineSizePt, double? BlockSizePt) GetContainerRelativeUnitBasis() => (null, null, null, null);
        /// <summary>
        /// The element as <c>var()</c> resolution and attribute reads see it: the element itself in everything but its custom properties, which are the ones this style has (the element's own are those of the last
        /// style the page's boxes gave it, not of the one being made).
        /// </summary>
        /// <summary>A node view that stands for another node: what asks for identity (the place among siblings) asks the node behind it.</summary>
        internal interface IWrappedNode
        {
            ICssDomNode Inner { get; }
        }

        private sealed class BuilderNode(StyleBuilder builder, ICssDomNode inner) : ICssDomNode, IWrappedNode
        {
            public string? TagName => inner.TagName;

            public string? GetAttribute(string name) => inner.GetAttribute(name);

            public StringComparison NameComparison => inner.NameComparison;

            public ICssDomNode? Parent => inner.Parent;

            public IReadOnlyList<ICssDomNode> Children => inner.Children;

            public bool IsRoot => inner.IsRoot;

            public bool IsEmpty => inner.IsEmpty;

            public Dictionary<string, string>? CustomProperties
            {
                get => builder.CustomProperties;
                set => builder.CustomProperties = value;
            }

            public ICssDomNode Inner => inner;

            public override bool Equals(object? obj) => obj is BuilderNode other ? inner.Equals(other.Inner) : inner.Equals(obj);

            public override int GetHashCode() => inner.GetHashCode();
        }
    }
}
