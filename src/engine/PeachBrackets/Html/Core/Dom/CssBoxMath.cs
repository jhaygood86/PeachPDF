using PeachDrawing.Core;
using PeachBrackets.Css;
using PeachBrackets.Html.Parse;
using PeachBrackets.MathML;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace PeachBrackets.Html.Dom
{
    /// <summary>
    /// CSS box for an inline <c>&lt;math&gt;</c> element. Mirrors <see cref="CssBoxSvg"/>'s
    /// replaced-element pattern (a phantom <see cref="CssRectMath"/> word makes it participate in
    /// normal inline flow/line-breaking/min-max-width), but takes full manual control of what its
    /// descendant boxes mean: they are never laid out or painted through the generic box pipeline -
    /// <see cref="MathTreeBuilder"/> reads them once (via <see cref="MathML.CssBoxMathSourceNode"/>) as
    /// a plain tag/attribute data source and converts them into an internal <see cref="MathDocument"/>
    /// presentation tree, which <see cref="MathLayoutEngine"/> then lays out and
    /// <c>MathFragmentPainter</c>/<c>MathRenderer</c> paint directly.
    /// <para>
    /// Unlike <see cref="CssBoxSvg"/>, an explicit CSS <c>width</c>/<c>height</c> does not rescale the
    /// formula's own internal typesetting (MathML Core doesn't characterize <c>&lt;math&gt;</c> as a
    /// replaced element the way <c>&lt;img&gt;</c>/<c>&lt;svg&gt;</c> are, so there is no aspect-ratio-
    /// preserving stretch step to run) - it only resizes this box's own reported extent, each axis
    /// independently, matching real browser behavior: the content can then overflow or leave extra
    /// space, exactly like an ordinary (non-replaced) box whose content doesn't fit its author-specified
    /// size. See <see cref="MeasureWordsSize"/>.
    /// </para>
    /// </summary>
    internal sealed class CssBoxMath : CssBox
    {
        internal override bool IsFormulaBox => true;

        private readonly CssRectMath _mathWord;
        private MathDocument? _document;
        private MathBox? _layout;
        private string? _serializedSource;
        private MathSourceElement? _source;
        private bool _baselineLowered;

        public CssBoxMath(CssBox? parent, HtmlTag tag)
            : base(parent, tag)
        {
            _mathWord = new CssRectMath(this);
            Words.Add(_mathWord);
        }

        /// <summary>
        /// The markup of this <c>&lt;math&gt;</c> as source elements instead of child boxes, while the parser has built it that way
        /// and no rule needs the elements to be boxes (see <see cref="SettleSource"/>); null once it has been materialized, once it
        /// has been laid out, or when the markup was parsed into boxes. Its root is this element's own node.
        /// </summary>
        internal MathSourceElement? Source => _source;

        /// <summary>Starts the source tree the parser then fills in, in place of child boxes.</summary>
        internal MathSourceElement BeginSource()
        {
            SourceStarted = true;
            return _source = new MathSourceElement(HtmlTag, this, null);
        }

        /// <summary>Whether the parser has started a source tree for this box, which ends the parser's offer of one for it.</summary>
        internal bool SourceStarted { get; private set; }

        internal override IReadOnlyList<ICssDomNode> SelectorChildren => _source is { } source ? source.ChildNodes : base.SelectorChildren;

        internal override bool IsEmptyForSelectors => _source is { } source ? source.IsEmpty : base.IsEmptyForSelectors;

        /// <summary>
        /// Decides at the cascade whether the source tree can stay as it is. It can when no element in it has a style of its own that
        /// anything reads: the math builder reads only an element's colour, and an element is never laid out or painted as a box, so
        /// with no rule that declares more than purely visual properties (see
        /// <see cref="CssData.AnyConsequentialRuleMatches"/>) matching it, and no <c>style</c>, <c>color</c> (a presentational hint for
        /// the colour) or <c>id</c> (an anchor target) attribute on it, every element's colour is this box's own. Otherwise the
        /// tree becomes the boxes the parser would have built, and the cascade goes on over those.
        /// </summary>
        internal void SettleSource(CssData cssData, MediaQueryContext media, ContainerQuerySizes? containerSizes)
        {
            if (_source is not null && !InheritsItsColour(_source, cssData, media, containerSizes))
                MaterializeSource();
        }

        private static bool InheritsItsColour(MathSourceElement parent, CssData cssData, MediaQueryContext media, ContainerQuerySizes? containerSizes)
        {
            foreach (var element in parent.ElementChildren)
            {
                var tag = element.Tag!;
                if (tag.HasAttribute("style") || tag.HasAttribute("color") || tag.HasAttribute("id") || tag.HasAttribute("mathbackground") || tag.HasAttribute("mathcolor")) return false;
                if (cssData.AnyConsequentialRuleMatches(media, element, containerSizes)) return false;
                if (!InheritsItsColour(element, cssData, media, containerSizes)) return false;
            }

            return true;
        }

        /// <summary>Turns the source tree into the child boxes the parser builds for markup, for a <c>&lt;math&gt;</c> whose content some rule can reach.</summary>
        internal void MaterializeSource() => MaterializeSource(null);

        /// <summary>As <see cref="MaterializeSource()"/>, and answers the box built for <paramref name="track"/> (this box for the root).</summary>
        internal CssBox? MaterializeSource(MathSourceElement? track)
        {
            if (_source is not { } source) return null;

            _source = null;
            CssBox? tracked = ReferenceEquals(track, source) ? this : null;

            // This box's own ::after was generated at its cascade, ahead of this: the children go in front of it, as they were when the
            // parser built them before the cascade ran.
            var generatedAfter = Boxes.Where(b => b.IsAfterPseudoElement).ToList();
            foreach (var box in generatedAfter) Boxes.Remove(box);

            foreach (var child in source.ChildNodes)
            {
                Materialize(this, child, track, ref tracked);
            }

            Boxes.AddRange(generatedAfter);

            return tracked;
        }

        private static void Materialize(CssBox parent, MathSourceElement node, MathSourceElement? track, ref CssBox? tracked)
        {
            if (node.Tag is null)
            {
                CreateBox(parent).Text = node.Text;
                return;
            }

            var box = CreateBox(node.Tag, parent);
            if (ReferenceEquals(node, track)) tracked = box;

            // A token's text sits on its element, as the parser keeps it.
            if (node.Text is { } text && !box.TryAbsorbForeignText(text)) CreateBox(box).Text = text;

            foreach (var child in node.ChildNodes)
            {
                Materialize(box, child, track, ref tracked);
            }
        }

        internal override async ValueTask MeasureWordsSize(Canvas g)
        {
            if (!_wordsSizeMeasured)
            {
                // The HTML the tokens hold is laid out by the box layout, which is asynchronous, so before the formula's own layout, which is not.
                if (_layout is null && HtmlContainer is { } container)
                    await MathHtmlTokens.LayOutAsync(g, this, container);

                EnsureLayout(g);
                MeasureWordSpacing(g);
                _wordsSizeMeasured = true;
            }

            if (_layout is { } layout)
            {
                // The formula's baseline is the one its elements sit on, which is not its bottom: what hangs below it hangs below the text's baseline too (MathML
                // Core: the box is aligned on its baseline like an inline-block's). A box that asks to sit on the baseline is lowered by its descent, which the line
                // then sizes itself from, as it does for any vertical-align length.
                if (!_baselineLowered && layout.Descent > 0 && !IsOutOfFlow && DerivedStyle.ActualDisplay != Keywords.Block && VerticalAlign.Value is { IsValue: false, Keyword: VerticalAlignment.Baseline })
                {
                    var px = layout.Descent / (0.75 * (HtmlContainer?.RenderContext?.LayoutUnitsPerPoint ?? 1.0));
                    VerticalAlign = CssKeywordOrValueParser.FromCssText<VerticalAlignment, LengthOrCalc>(
                        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{-px:0.####}px"),
                        Map.VerticalAlignments, CssValueParser.TryParseLengthOrCalc, VerticalAlignment.Baseline);
                    _baselineLowered = true;
                }

                // An explicit CSS width/height overrides this box's own reported size per axis,
                // independently - reusing CssLayoutEngine's own absolute-length resolution (the same one
                // img/svg's intrinsic-size override uses) plus the same percentage-of-containing-block
                // handling ordinary CSS boxes get, not the full aspect-ratio-driven MeasureIntrinsicSize,
                // since math content never stretches to fit.
                var pixelsPerPoint = HtmlContainer?.RenderContext?.LayoutUnitsPerPoint ?? 1.0;

                // Size containment (css-contain-2 §3.1): the natural size is nothing, or the contain-intrinsic size.
                var naturalWidth = AppliesSizeContainmentInAxis(widthAxis: true) ? ContainIntrinsicLength(widthAxis: true) ?? 0 : layout.InlineSize;
                var naturalHeight = AppliesSizeContainmentInAxis(widthAxis: false) ? ContainIntrinsicLength(widthAxis: false) ?? 0 : layout.Ascent + layout.Descent;

                _mathWord.Width = ResolveAxis(new CssLength(Width), naturalWidth, ContainingBlock.Size.Width, pixelsPerPoint);
                _mathWord.Height = ResolveAxis(new CssLength(Height), naturalHeight, ContainingBlock.Size.Height, pixelsPerPoint);
            }
        }

        static double ResolveAxis(CssLength length, double natural, double containingBlockSize, double pixelsPerPoint)
        {
            if (CssLayoutEngine.TryResolveAbsolute(length, pixelsPerPoint, out var absoluteUnits))
                return absoluteUnits;
            // >= 0, not > 0: an explicit "0%" is a real, zero-size override, not "no override given" -
            // unlike TryResolveAbsolute's own zero-rejection above (shared with img/svg, pre-existing,
            // out of scope here), this percentage branch is new/local to CssBoxMath, so it can get this
            // right without touching that shared helper's behavior.
            if (length is { Number: >= 0, IsPercentage: true })
                return length.Number * containingBlockSize;
            return natural;
        }

        /// <summary>
        /// The phantom word carrying this box's replaced content, whose own rectangle positions the
        /// rendered formula within the box. Read by <c>MathFragmentPainter</c>.
        /// </summary>
        internal CssRectMath MathWord => _mathWord;

        /// <summary>
        /// How far below the word's top the formula's content starts: the border and padding above it for an inline formula, whose word sits at the top of its border box; none for a
        /// block formula, whose word is already at the top of its content (a block's line starts there).
        /// </summary>
        internal double ContentTopBelowWord => DerivedStyle.ActualDisplay == Keywords.Block ? 0 : ActualBorderTopWidth + ActualPaddingTop;

        /// <summary>The laid-out formula. Null only if <see cref="EnsureLayout"/> has not run yet.</summary>
        internal MathBox? Layout => _layout;

        /// <summary>
        /// How far from the content box's start the formula is drawn when the box is a block (MathML Core 3.1, <c>display: block math</c>): centered when it fits, "safely" - when it
        /// does not, it is held to the start edge so that all of it can be reached by scrolling: the left under left-to-right, the right (the formula overflowing to the left)
        /// under right-to-left. Zero for an inline formula, which is as wide as its content.
        /// </summary>
        internal double ContentOffsetX
        {
            get
            {
                if (_layout is not { } layout || DerivedStyle.ActualDisplay != Keywords.Block)
                    return 0;

                var available = Size.Width;
                var free = available - layout.InlineSize;
                var offset = free >= 0 ? free / 2 : Direction.Value == DirectionMode.Rtl ? free : 0;

                // On a whole CSS pixel when the boxes are, as the corner of the formula's content is.
                if (HtmlContainer is { SnapBoxDecorationsToCssPixels: true })
                {
                    var pixel = 0.75 * (HtmlContainer.RenderContext?.LayoutUnitsPerPoint ?? 1.0);
                    offset = System.Math.Round(offset / pixel, System.MidpointRounding.AwayFromZero) * pixel;
                }

                return offset;
            }
        }

        /// <summary>
        /// The original <c>&lt;math&gt;</c> markup, re-serialized (see <see cref="MathMlSerializer"/>)
        /// - captured before <c>Boxes</c> is cleared below. Used only for the PDF 2.0 <c>/AF</c>
        /// MathML-source attachment on a tagged <c>Formula</c> structure element (see
        /// <c>StructureTagBuilder.AttachMathMlSource</c>); null only if <see cref="EnsureLayout"/> has
        /// not run yet.
        /// </summary>
        internal string? SerializedSource => _serializedSource;

        /// <summary>The formula said in English (see <see cref="MathSpeech"/>), worked out with <see cref="SerializedSource"/> before the child boxes were dropped; null before layout.</summary>
        internal string? SpokenText { get; private set; }

        /// <summary>
        /// Builds the presentation tree and lays it out from this element's own children, once.
        /// Synchronous: unlike <see cref="CssBoxSvg"/>, MathML has no external resources
        /// (<c>&lt;image&gt;</c> hrefs, etc.) to prefetch first.
        /// </summary>
        internal void EnsureLayout(Canvas g)
        {
            if (_layout is not null)
                return;

            IMathSourceNode sourceNode = _source is { } source ? source : new CssBoxMathSourceNode(this);
            _serializedSource = MathMlSerializer.Serialize(sourceNode);
            SpokenText = MathSpeech.Speak(sourceNode);
            _document = MathTreeBuilder.Build(sourceNode, HtmlContainer!.RenderContext);

            // The root-relative units (rem/rex/rch/...) are the HTML root element's, found from this box; its size is in true points.
            _document.RootFonts = DerivedStyle;
            _document.RightToLeft = Direction.Value == DirectionMode.Rtl;
            _document.RootFontSizePt = GetRemHeight();
            _layout = MathLayoutEngine.Layout(_document, g);

            // The parser builds a real (generic) CssBox for every MathML child element so
            // MathTreeBuilder can read tag names/attributes off them - but once the presentation tree
            // above is built, those boxes must not stick around: the base CssBox layout/paint pipeline
            // (which this class does not override) treats a box with children as a container and skips
            // populating its own Rectangles/line-box bookkeeping, breaking this box's own background/
            // border/content positioning. Clearing them makes this box a true leaf (one phantom word,
            // no children), exactly like CssBoxSvg/CssBoxImage.
            _elementBoxes = [.. Boxes];
            Boxes.Clear();
            _source = null;
            CollectElementRects(_layout, 0, 0, _layout.Ascent);
            foreach (var box in _elementBoxes)
                LayOutOutOfFlow(box, sourceNode, g);
            GiveElementsTheirSizes();
        }

        // An element's size is what a percentage of its own box, such as the origin of its transform, is of.
        private void GiveElementsTheirSizes()
        {
            foreach (var (element, r) in _elementRects)
            {
                element.Size = new Size(r.Width, r.Height);
                element.DerivedStyle.InvalidateTransform();
            }
        }

        // An absolutely positioned element is out of its parent's layout and is sized by what it holds, as a formula of its own: laid out here, found by its rectangle
        // like the others (the place its offsets give it is worked out when it is read).
        private void LayOutOutOfFlow(CssBox box, IMathSourceNode formula, Canvas g)
        {
            if (box.IsAbsolutelyPositioned && box.DerivedStyle.ActualDisplay != Keywords.None)
            {
                var document = MathTreeBuilder.Build(new MathOutOfFlowRoot(formula, new CssBoxMathSourceNode(box)), HtmlContainer!.RenderContext);
                document.RootFonts = DerivedStyle;
                document.RootFontSizePt = GetRemHeight();
                var layout = MathLayoutEngine.Layout(document, g);
                CollectElementRects(layout, 0, 0, layout.Ascent);
            }

            foreach (var child in box.Boxes)
                LayOutOutOfFlow(child, formula, g);
        }

        /// <summary>Gives the elements the formula holds as source the next ordinals, in document order (see <c>DomParser.NumberElements</c>).</summary>
        internal void NumberSourceElements(int[] next)
        {
            if (_source is { } source)
                NumberSource(source, next);
        }

        /// <summary>How many elements the formula holds as source.</summary>
        internal int CountSourceElements() => _source is { } source ? CountSource(source) : 0;

        private static int CountSource(MathSourceElement parent)
        {
            var count = 0;
            foreach (var child in parent.ChildNodes)
            {
                if (child.Tag is not null)
                    count += 1 + CountSource(child);
            }

            return count;
        }

        private static void NumberSource(MathSourceElement parent, int[] next)
        {
            foreach (var child in parent.ChildNodes)
            {
                if (child.Tag is { } tag)
                {
                    tag.SourceOrdinal = next[0]++;
                    NumberSource(child, next);
                }
            }
        }

        /// <summary>What one element of the formula draws itself: the layout box that stands for it, where that box's own origin (its left edge on its baseline) is from the corner of the element's border box, and whether it is under a phantom.</summary>
        internal readonly record struct ElementContent(MathBox Box, double AnchorX, double AnchorY, bool Invisible, double HtmlAnchorX = 0, double HtmlAnchorY = 0);

        private readonly Dictionary<CssBox, ElementContent> _elementContent = new(ReferenceEqualityComparer.Instance as IEqualityComparer<CssBox>);

        /// <summary>What <paramref name="element"/> draws itself, or false when it draws nothing of its own (it only wraps, or holds inline elements).</summary>
        internal bool TryGetElementContent(CssBox element, out ElementContent content) => _elementContent.TryGetValue(element, out content);

        /// <summary>Whether the formula gave <paramref name="element"/> a rectangle, so that it is painted as a fragment of its own.</summary>
        internal bool HasElementRect(CssBox element) => _elementRects.ContainsKey(element);

        /// <summary>Whether an element of the formula is out of its flow, so that it is drawn where its offsets put it whatever the formula's own size is.</summary>
        internal bool HasOutOfFlowElements => _elementRects.Keys.Any(e => e.IsOutOfFlow);

        private List<CssBox> _elementBoxes = [];
        private readonly Dictionary<CssBox, (double X, double Y, double Width, double Height)> _elementRects = new(ReferenceEqualityComparer.Instance as IEqualityComparer<CssBox>);

        /// <summary>The element boxes the formula was built from (the direct children it took out of <see cref="CssBox.Boxes"/>), so they can still be found.</summary>
        internal IReadOnlyList<CssBox> ElementBoxes => _elementBoxes;

        // Each element's rectangle in layout units (what a MathBox is measured in), relative to the formula's top left: the layout's boxes sit at offsets from the parent's origin on its baseline.
        private void CollectElementRects(MathBox box, double x, double baselineY, double rootAscent, bool invisible = false)
        {
            invisible |= box.Invisible;
            if (box.Node is { } node && (node.Origin is not null || node.SharedOrigins is not null))
            {
                // The element's own box is the border box: what the formula laid out around it, less the margin.
                var (marginTop, marginRight, marginBottom, marginLeft) = box.Margin ?? default;
                var rect = (x + marginLeft, baselineY - box.Ascent + marginTop + rootAscent,
                    box.InlineSize - marginLeft - marginRight, box.Ascent + box.Descent - marginTop - marginBottom);
                if (node.Origin is { } element && !ReferenceEquals(element, this))
                {
                    if (_elementRects.TryAdd(element, rect))
                    {
                        // Where what the element draws itself (its text, its rules, its glyphs) is anchored, from the corner of its border box.
                        // What a token holds in HTML is drawn where the token itself is, inside what the formula put around it (its margin, border and padding are boxes
                        // of their own around the token's).
                        double htmlX = x, htmlY = baselineY;
                        for (var inner = box; inner.Children.Count == 1; inner = inner.Children[0].Box)
                        {
                            htmlX += inner.Children[0].X;
                            htmlY += inner.Children[0].Y;
                        }

                        _elementContent[element] = new ElementContent(box, x - rect.Item1, baselineY + rootAscent - rect.Item2, invisible, htmlX - rect.Item1, htmlY + rootAscent - rect.Item2);
                        element.FormulaOwner = this;
                    }

                    if (node is MathTokenNode { HtmlSize: null })
                        {
                        // What the token's text takes is its content, which a box of its own (a width, a padding) may leave away from the start of the border box.
                        if (box.Margin is not null && box.Children.Count == 1)
                        {
                            var content = box.Children[0];
                            PlaceInlineChildren(element, x + content.X, baselineY + content.Y - content.Box.Ascent + rootAscent, content.Box.InlineSize, content.Box.Ascent + content.Box.Descent);
                        }
                        else
                            PlaceInlineChildren(element, rect.Item1, rect.Item2, rect.Item3, rect.Item4);
                    }
                }

                // An element that has no node of its own (mstyle, semantics, merror around an inferred row) is the box of the node it wraps.
                if (node.SharedOrigins is { } shared)
                {
                    // What the element wraps has the margin of its own element: the one around it is the whole of the box it wraps.
                    var around = box.Margin is null ? rect : (x, baselineY - box.Ascent + rootAscent, box.InlineSize, box.Ascent + box.Descent);
                    foreach (var other in shared)
                    {
                        if (_elementRects.TryAdd(other, around))
                            other.FormulaOwner = this;
                    }
                }
            }

            foreach (var child in box.Children)
                CollectElementRects(child.Box, x + child.X, baselineY + child.Y, rootAscent, invisible);
        }

        // The inline elements a token holds (an HTML span inside an mi) are set one after the other along the token's text: each takes the share of its width
        // that its text is of the whole, and the token's height.
        private void PlaceInlineChildren(CssBox token, double x, double y, double width, double height)
        {
            static int Length(CssBox b) => b.HtmlTag is not null && (b.DerivedStyle.ActualDisplay == Keywords.None || b.IsOutOfFlow) ? 0 : b.Boxes.Count > 0 ? b.Boxes.Sum(Length) : b.Text?.Length ?? 0;

            var total = System.Math.Max(1, token.Boxes.Sum(Length));
            var offset = 0;
            foreach (var child in token.Boxes)
            {
                var length = Length(child);
                if (child.HtmlTag is not null)
                {
                    var childX = x + width * offset / total;
                    var childWidth = width * length / total;
                    if (_elementRects.TryAdd(child, (childX, y, childWidth, height)))
                        child.FormulaOwner = this;

                    PlaceInlineChildren(child, childX, y, childWidth, height);
                }

                offset += length;
            }
        }

        /// <summary>
        /// The elements the formula laid out with the rectangle each took relative to the formula's top left, in layout units, parents before their
        /// children: the order their own backgrounds and borders are painted in, under the text.
        /// </summary>
        internal IEnumerable<(CssBox Element, Rect Rectangle)> ElementRectsInPaintOrder()
        {
            var offset = ContentOffsetX;
            foreach (var (element, r) in _elementRects)
                yield return (element, new Rect(r.X + offset, r.Y, r.Width, r.Height));
        }

        /// <summary>Where <paramref name="element"/> (a MathML element inside this formula) ended up, in layout units; false when the formula did not lay it out.</summary>
        internal bool TryGetElementRect(CssBox element, out Rect rect)
        {
            if (!_elementRects.TryGetValue(element, out var r))
            {
                rect = default;
                return false;
            }

            rect = new Rect(_mathWord.Left + ContentOffsetX + r.X, _mathWord.Top + r.Y, r.Width, r.Height);
            return true;
        }

        /// <summary>
        /// Where an absolutely or fixed positioned element of a formula sits: its <c>left</c> and <c>top</c> measured from the padding edge of its containing block (the
        /// viewport's corner for a fixed one), as the box would be if the formula laid it out like any other box. An offset that is <c>auto</c> leaves its place in the formula.
        /// </summary>
        /// <param name="box">the element</param>
        /// <param name="rect">where the formula put it</param>
        /// <returns>the rectangle it occupies</returns>
        internal static Rect PlaceOutOfFlow(CssBox box, Rect rect)
        {
            if (!box.IsAbsolutelyPositioned)
                return rect;

            var x = rect.X;
            var y = rect.Y;
            double originX, originY, width, height;
            var container = box.HtmlContainer;
            var containingBlock = box.Position.Value == PositionMode.Fixed ? null : PeachBrackets.Html.Utils.DomUtils.GetNearestPositionedAncestor(box);
            if (containingBlock is not null && PeachBrackets.Html.Utils.DomUtils.FormsAbsoluteContainingBlock(containingBlock))
            {
                originX = containingBlock.Location.X + containingBlock.ActualBorderLeftWidth;
                originY = containingBlock.Location.Y + containingBlock.ActualBorderTopWidth;
                width = containingBlock.Size.Width;
                height = containingBlock.Size.Height;
            }
            else
            {
                originX = container?.MarginLeft ?? 0;
                originY = container?.MarginTop ?? 0;
                width = container?.PageSize.Width ?? 0;
                height = container?.PageSize.Height ?? 0;
            }

            if (box.Left.Value.IsValue)
                x = originX + box.ActualMarginLeft + CssBox.ResolveOffsetOrZero(box.Left, width, box);
            if (box.Top.Value.IsValue)
                y = originY + box.ActualMarginTop + CssBox.ResolveOffsetOrZero(box.Top, height, box);

            return new Rect(x, y, rect.Width, rect.Height);
        }

        /// <summary>Whether <paramref name="box"/> is inside a formula (a <c>math</c> element's descendant).</summary>
        internal static bool IsInFormula(CssBox box)
        {
            for (var ancestor = box.ParentBox; ancestor is not null; ancestor = ancestor.ParentBox)
            {
                if (ancestor is CssBoxMath)
                    return true;
            }

            return false;
        }

        /// <summary>
        /// How far an element of the HTML a token holds is from where the box layout put it: that layout was made in a holder of its own, whose corner the formula then puts where
        /// the token's content is drawn (the same place <c>MathElementFragmentPainter</c> draws the frozen content at).
        /// </summary>
        /// <param name="box">the element</param>
        /// <param name="dx">what to add to its x</param>
        /// <param name="dy">what to add to its y</param>
        /// <returns>whether the element is inside the HTML of a token of a laid-out formula</returns>
        internal static bool TryGetHtmlContentOffset(CssBox box, out double dx, out double dy)
        {
            dx = dy = 0;
            for (var ancestor = box.ParentBox; ancestor is not null; ancestor = ancestor.ParentBox)
            {
                if (ancestor is CssBoxMath)
                    return false;

                if (ancestor.MathHtml is { } html && ancestor.FormulaOwner is { } math && math.TryGetElementRect(ancestor, out var rect) && math.TryGetElementContent(ancestor, out var content))
                {
                    dx = rect.X + content.HtmlAnchorX - html.OriginX;
                    dy = rect.Y + content.HtmlAnchorY - html.Baseline - html.OriginY;
                    return true;
                }
            }

            return false;
        }

        /// <summary>The rectangle of <paramref name="box"/> when it is an element inside a laid-out formula.</summary>
        internal static bool TryGetElementRectInFormula(CssBox box, out Rect rect)
        {
            for (var ancestor = box.ParentBox; ancestor is not null; ancestor = ancestor.ParentBox)
            {
                if (ancestor is CssBoxMath math)
                    return math.TryGetElementRect(box, out rect);
            }

            rect = default;
            return false;
        }
    }
}
