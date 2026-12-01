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

        /// <inheritdoc/>
        internal override ICssDomNode SelectorNode => _node;

        /// <inheritdoc/>
        internal override HtmlTag? ElementTag => _tag;

        /// <inheritdoc/>
        internal override bool InForeignContent => _inForeignContent;

        /// <inheritdoc/>
        internal override bool HasElement => _tag is not null;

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
    }
}
