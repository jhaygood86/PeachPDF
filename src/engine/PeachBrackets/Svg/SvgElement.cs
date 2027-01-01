// "Therefore those skilled at the unorthodox
// are infinite as heaven and earth,
// inexhaustible as the great rivers.
// When they come to an end,
// they begin again,
// like the days and months;
// they die and are reborn,
// like the four seasons."
//
// - Sun Tsu,
// "The Art of War"

using PeachDrawing.Text.Shaping;
using PeachBrackets.Css;
using PeachDrawing.Core;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace PeachBrackets.Svg
{
    /// <summary>
    /// Base class for a paintable node in the SVG scene graph. This is a purely internal model built
    /// once from a parsed SVG document/subtree - it is not a <see cref="Html.Dom.CssBox"/> and
    /// never participates in CSS layout. Properties are mutable only so <see cref="SvgTreeBuilder"/>
    /// can fill in the shared presentation attributes (fill/stroke/opacity/transform/clip) via one
    /// common helper after constructing each element kind's own specific properties; once built, a
    /// document's elements are not mutated again.
    /// </summary>
    internal abstract class SvgElement
    {
        public string? Id { get; set; }

        /// <summary>Default per SVG spec: fill defaults to solid black.</summary>
        public SvgPaint Fill { get; set; } = SvgPaint.Solid(PaintColor.Black);

        /// <summary>Default per SVG spec: stroke defaults to none.</summary>
        public SvgPaint Stroke { get; set; } = SvgPaint.None;

        public double StrokeWidth { get; set; } = 1;

        /// <summary>Default per SVG spec.</summary>
        public double StrokeMiterLimit { get; set; } = 4;

        /// <summary>Group/element opacity - not inherited (applied as compositing alpha down the subtree), unlike <see cref="FillOpacity"/>/<see cref="StrokeOpacity"/>.</summary>
        public double Opacity { get; set; } = 1;

        /// <summary>Inherited, independent of <see cref="Opacity"/> and <see cref="StrokeOpacity"/>.</summary>
        public double FillOpacity { get; set; } = 1;

        /// <summary>Inherited, independent of <see cref="Opacity"/> and <see cref="FillOpacity"/>.</summary>
        public double StrokeOpacity { get; set; } = 1;

        /// <summary>Inherited. Governs how a self-intersecting fill's interior is determined.</summary>
        public FillMode FillRule { get; set; } = FillMode.Nonzero;

        /// <summary>
        /// The element's own <c>pointer-events</c> declaration, or null when it declares none (or <c>inherit</c>) and so takes its parent's. The
        /// inheritance is resolved where the value is read, from the host box down, because the first element's parent is an HTML box.
        /// </summary>
        public PeachBrackets.Css.PointerEvents? PointerEvents { get; set; }

        /// <summary>The resolved, inherited <c>visibility</c>: false for <c>hidden</c>/<c>collapse</c>. A hidden element is not painted but stays in bounding boxes, clip paths and text layout.</summary>
        public bool Visible { get; set; } = true;

        /// <summary>The inherited <c>shape-rendering</c>: <c>crispEdges</c> and <c>optimizeSpeed</c> draw the shape without antialiasing.</summary>
        public PeachBrackets.Css.ShapeRenderingMode ShapeRendering { get; set; } = PeachBrackets.Css.ShapeRenderingMode.Auto;

        /// <summary><c>vector-effect: non-scaling-stroke</c>: the stroke is drawn at its width in the host's coordinate space, whatever transform the shape is under.</summary>
        public bool NonScalingStroke { get; set; }

        /// <summary>Inherited. Default per SVG spec.</summary>
        public LineCap StrokeLineCap { get; set; } = LineCap.Butt;

        /// <summary>Inherited. Default per SVG spec.</summary>
        public LineJoin StrokeLineJoin { get; set; } = LineJoin.Miter;

        /// <summary>Inherited. Empty means a solid (non-dashed) stroke.</summary>
        public double[] StrokeDashArray { get; set; } = [];

        /// <summary>Inherited.</summary>
        public double StrokeDashOffset { get; set; }

        public string? ClipPathRef { get; set; }

        /// <summary>Not inherited (like <see cref="ClipPathRef"/>). Id of a <c>&lt;mask&gt;</c> def (see <see cref="SvgDocument.Masks"/>), or null for none.</summary>
        public string? MaskRef { get; set; }

        /// <summary>
        /// Not inherited (like <see cref="ClipPathRef"/>/<see cref="MaskRef"/>). Id of a
        /// <c>&lt;filter&gt;</c> def (see <see cref="SvgDocument.Filters"/>), or null for none. A
        /// reference to an id that isn't in <see cref="SvgDocument.Filters"/> (never registered because
        /// its primitive graph wasn't natively representable, or simply doesn't exist) renders this
        /// element completely unfiltered, same as an unresolved <see cref="MaskRef"/>.
        /// </summary>
        public string? FilterRef { get; set; }

        private Matrix3x2? _transform;
        private Matrix4x4? _transform3D;

        private (Matrix3x2? Affine, Matrix4x4? Full) ResolveTransform()
        {
            if (DeferredTransform?.Resolve(this) is { } deferred)
                return (deferred.Affine, deferred.Full);

            return (_transform, _transform3D);
        }

        /// <summary>
        /// The element's own transform, about <see cref="TransformOrigin"/> when it has one. The origin of a <c>fill-box</c> or <c>stroke-box</c> depends
        /// on the element's bounding box, which a group only has once its children are built, so it is applied when the transform is read. When the transform
        /// holds a 3D function (<see cref="Transform3D"/>) this is that matrix's orthographic projection onto the plane, which is what the bounds, link and ink-extent
        /// readers (and a renderer that cannot do 3D) work from.
        /// </summary>
        public Matrix3x2? Transform
        {
            get
            {
                var (affine, full) = ResolveTransform();

                if (full is { } matrix4 && TransformOrigin is { } origin3D)
                {
                    var turned = origin3D.Apply(matrix4, this);
                    return new Matrix3x2(turned.M11, turned.M12, turned.M21, turned.M22, turned.M41, turned.M42);
                }

                return affine is { } resolved && TransformOrigin is { } origin ? origin.Apply(resolved, this) : affine;
            }
            set => _transform = value;
        }

        /// <summary>
        /// The element's full 4x4 transform, about <see cref="TransformOrigin"/> (its z offset included), when the transform list holds a 3D function (CSS Transforms 2
        /// section 11); null for a 2D list. The renderer draws such an element through the projective path instead of a plain matrix.
        /// </summary>
        public Matrix4x4? Transform3D
        {
            get
            {
                var full = ResolveTransform().Full;
                return full is { } matrix && TransformOrigin is { } origin ? origin.Apply(matrix, this) : full;
            }
            set => _transform3D = value;
        }

        /// <summary>
        /// Not inherited. <c>perspective</c>: the distance (user units) from the viewer to the z=0 plane for this element's children, or null for <c>none</c>. It
        /// is the container's property and does not move the element itself (CSS Transforms 2 section 8).
        /// </summary>
        public double? Perspective { get; set; }

        /// <summary>Not inherited. <c>perspective-origin</c>: the vanishing point of <see cref="Perspective"/>; the initial value is <c>50% 50%</c> of the reference box.</summary>
        public SvgTransformOrigin? PerspectiveOrigin { get; set; }

        /// <summary>Not inherited. <c>transform-style: preserve-3d</c>: this container's children share one 3D rendering context with it.</summary>
        public bool PreserveThreeD { get; set; }

        /// <summary>Not inherited. <c>backface-visibility: hidden</c>: the element paints nothing while its back faces the viewer.</summary>
        public bool BackfaceHidden { get; set; }

        /// <summary>The transform as written when it holds a percentage of a <c>fill-box</c> or <c>stroke-box</c>, resolved against the element's geometry each time <see cref="Transform"/> is read; null otherwise.</summary>
        public SvgDeferredTransform? DeferredTransform { get; set; }

        /// <summary><c>transform-origin</c> and <c>transform-box</c> as declared, or null when there is no <c>transform-origin</c> (an SVG element's initial origin is the user-space origin).</summary>
        public SvgTransformOrigin? TransformOrigin { get; set; }

        /// <summary>Inherited. Id of a <c>&lt;marker&gt;</c> def (see <see cref="SvgDocument.Markers"/>), or null for none. Only consulted for shapes markers can attach to - see <see cref="SvgMarkerGeometry"/>.</summary>
        public string? MarkerStartRef { get; set; }

        /// <summary>Inherited. See <see cref="MarkerStartRef"/>.</summary>
        public string? MarkerMidRef { get; set; }

        /// <summary>Inherited. See <see cref="MarkerStartRef"/>.</summary>
        public string? MarkerEndRef { get; set; }
    }

    internal class SvgGroupElement : SvgElement
    {
        public List<SvgElement> Children { get; } = [];
    }

    /// <summary>
    /// An <c>&lt;a&gt;</c> element - groups children exactly like <c>&lt;g&gt;</c>, but also carries a
    /// link target. Rendering it additionally reports a PDF link annotation covering the (axis-aligned
    /// bounding box of the) transformed rendered area - see <see cref="SvgRenderer"/>. An <c>&lt;a&gt;</c>
    /// with no <c>href</c> still renders its children normally, just without becoming a link (per spec).
    /// </summary>
    internal sealed class SvgAnchorElement : SvgGroupElement
    {
        public string? Href { get; set; }
    }

    internal sealed class SvgPathElement : SvgElement
    {
        public IReadOnlyList<PathSegment> Segments { get; set; } = [];
    }

    internal enum SvgTextAnchor { Start, Middle, End }

    /// <summary>Which side of a <c>&lt;textPath&gt;</c>'s path its glyphs read along (SVG 2 <c>side</c>).</summary>
    internal enum SvgTextPathSide { Left, Right }

    /// <summary>How a <c>&lt;textPath&gt;</c>'s glyphs follow its path (SVG 1.1 <c>method</c>): rigidly turned to the tangent (<see cref="Align"/>) or bent along the curve (<see cref="Stretch"/>).</summary>
    internal enum SvgTextPathMethod { Align, Stretch }

    /// <summary>One item of a text run's ordered <see cref="SvgTextElement.Content"/>: a text fragment or a child run.</summary>
    internal abstract class SvgTextContentItem;

    /// <summary>A run of this element's own (whitespace-collapsed) text, in document order among its content.</summary>
    internal sealed class SvgTextFragment : SvgTextContentItem
    {
        public string Text { get; set; } = "";
    }

    /// <summary>A child run (<c>&lt;tspan&gt;</c>/<c>&lt;tref&gt;</c>/<c>&lt;textPath&gt;</c>) in document order among its content.</summary>
    internal sealed class SvgTextSpan : SvgTextContentItem
    {
        public required SvgTextElement Run { get; init; }
    }

    /// <summary>One <c>text-shadow</c> layer of SVG text: offsets and blur radius in user units, and its colour (null: the text's own fill, <c>currentColor</c>).</summary>
    internal readonly record struct SvgTextShadow(double Dx, double Dy, double Blur, PaintColor? Color);

    /// <summary>
    /// A positioned text run - built from a <c>&lt;text&gt;</c>, <c>&lt;tspan&gt;</c>, <c>&lt;tref&gt;</c>,
    /// or <c>&lt;textPath&gt;</c> element (all share this shape; only the root of a subtree is ever an
    /// actual <c>&lt;text&gt;</c>). Its own text and child runs are held interleaved in document order in
    /// <see cref="Content"/> (so text authored after a child element keeps its place). <see cref="HasOwnX"/>/
    /// <see cref="HasOwnY"/> distinguish "this run starts a new absolute position (text chunk)" from
    /// "continues from the current position" - resolved at render time (see <see cref="SvgRenderer"/>).
    /// The per-character <c>x</c>/<c>y</c>/<c>dx</c>/<c>dy</c>/<c>rotate</c> lists (SVG 1.1 §10.4) are held
    /// in <see cref="XList"/>/<see cref="YList"/>/<see cref="DxList"/>/<see cref="DyList"/>/<see cref="RotateList"/>;
    /// they address this run's own characters (a value list on an ancestor also carries into a nested
    /// run's characters, innermost-wins). A solid <see cref="SvgElement.Fill"/> without positioning/rotation
    /// paints via the fast selectable <see cref="Canvas.DrawString(string, Font, PaintColor, PaintPoint, Size, double, FontPalette?, ShapeSettings?)"/> path; positioned/
    /// rotated glyphs, a gradient/pattern fill, or any <see cref="SvgElement.Stroke"/> outline each glyph.
    /// When <see cref="PathData"/> is set (a <c>&lt;textPath&gt;</c>), the run's glyphs lay along that path.
    /// </summary>

    internal sealed class SvgTextElement : SvgElement
    {
        public bool HasOwnX { get; set; }
        public bool HasOwnY { get; set; }
        public double X { get; set; }
        public double Y { get; set; }
        public double Dx { get; set; }
        public double Dy { get; set; }

        /// <summary>The leading <c>rotate</c> value (= <c>RotateList[0]</c>); the full per-character list is in <see cref="RotateList"/>.</summary>
        public double RotateDegrees { get; set; }

        /// <summary>Per-character absolute <c>x</c> list (SVG 1.1 §10.4); null when the attribute is absent.</summary>
        public double[]? XList { get; set; }

        /// <summary>Per-character absolute <c>y</c> list; null when absent.</summary>
        public double[]? YList { get; set; }

        /// <summary>Per-character relative <c>dx</c> list; null when absent.</summary>
        public double[]? DxList { get; set; }

        /// <summary>Per-character relative <c>dy</c> list; null when absent.</summary>
        public double[]? DyList { get; set; }

        /// <summary>Per-character <c>rotate</c> list (degrees); the last value repeats for the run's remaining characters. Null when absent.</summary>
        public double[]? RotateList { get; set; }

        public SvgTextAnchor TextAnchor { get; set; } = SvgTextAnchor.Start;

        /// <summary>The resolved (inherited) <c>direction</c> - <c>"ltr"</c> or <c>"rtl"</c>.</summary>
        public string Direction { get; set; } = "ltr";

        /// <summary>The resolved (inherited) <c>writing-mode</c>, parsed through the same
        /// <see cref="Map.WritingModes"/> table the HTML CSS-OM pipeline uses (see
        /// <c>SvgTreeBuilder.ApplyCommon</c>). <see cref="PeachBrackets.Css.WritingMode.SidewaysRl"/>/
        /// <see cref="PeachBrackets.Css.WritingMode.SidewaysLr"/> render as <see cref="PeachBrackets.Css.WritingMode.HorizontalTb"/>,
        /// matching the HTML pipeline's own scope (<c>WritingModeFrame.IsVertical</c>).</summary>
        public WritingMode WritingMode { get; set; } = WritingMode.HorizontalTb;

        /// <summary>The resolved (inherited) <c>text-orientation</c>, parsed through
        /// <see cref="Map.TextOrientations"/>. Only meaningful when <see cref="WritingMode"/> is
        /// vertical.</summary>
        public TextOrientation TextOrientation { get; set; } = TextOrientation.Mixed;

        /// <summary>The resolved <c>unicode-bidi</c> - not inherited (CSS Writing Modes 3 §5.2), so
        /// resolved fresh per run rather than threaded down like <see cref="Direction"/>.</summary>
        public string UnicodeBidi { get; set; } = "normal";

        /// <summary>
        /// <c>inline-size</c> (SVG 2 §11.7.1) of a <c>&lt;text&gt;</c> root: the width its auto-wrapped lines fill, in user units. Null for <c>auto</c> or
        /// absent. Only the root carries it; wrapping is horizontal-tb only.
        /// </summary>
        public double? InlineSize { get; set; }

        /// <summary>
        /// The region <c>shape-inside</c> (SVG 2 §11.7.2) fills with wrapped lines, as a flattened polygon in user space; null when the property is
        /// <c>none</c> or does not hold a basic shape this renderer resolves. Only a <c>&lt;text&gt;</c> root carries it.
        /// </summary>
        public PaintPoint[]? ShapeInside { get; set; }

        /// <summary>The <c>shape-subtract</c> regions (flattened polygons) cut out of <see cref="ShapeInside"/> or the <see cref="InlineSize"/> box.</summary>
        public IReadOnlyList<PaintPoint[]> ShapeSubtract { get; set; } = [];

        /// <summary>Whether this <c>&lt;text&gt;</c> root lays its characters out in auto-wrapped line boxes.</summary>
        public bool IsAutoWrapped => (InlineSize is not null || ShapeInside is not null) && !IsVerticalWriting;

        /// <summary>Whether <see cref="WritingMode"/> is a vertical one (wrapping does not apply to those).</summary>
        private bool IsVerticalWriting => WritingMode.IsVertical();

        /// <summary>The resolved <c>white-space</c> keyword (<c>normal</c>, <c>nowrap</c>, <c>pre</c>, <c>pre-wrap</c>, <c>pre-line</c>, <c>break-spaces</c>); inherited.</summary>
        public string WhiteSpace { get; set; } = "normal";

        /// <summary>The resolved <c>hyphens</c> keyword (<c>none</c>, <c>manual</c>, <c>auto</c>); inherited.</summary>
        public string Hyphens { get; set; } = "manual";

        /// <summary>The resolved <c>line-height</c> in user units; null for <c>normal</c> (the font's own line height).</summary>
        public double? LineHeight { get; set; }

        /// <summary>The resolved <c>text-indent</c> of a wrapped <c>&lt;text&gt;</c> root, in user units (a percentage already resolved against the line width).</summary>
        public double TextIndent { get; set; }

        /// <summary>The <c>text-align</c> keyword, or null when none was specified (the <c>text-anchor</c> then decides the alignment).</summary>
        public string? TextAlign { get; set; }

        /// <summary>The <c>&lt;textPath&gt;</c> <c>side</c> (default <see cref="SvgTextPathSide.Left"/>).</summary>
        public SvgTextPathSide Side { get; set; } = SvgTextPathSide.Left;

        /// <summary>The <c>&lt;textPath&gt;</c> <c>method</c> (default <see cref="SvgTextPathMethod.Align"/>). <c>spacing</c> needs no field: <c>auto</c> is laid out as <c>exact</c>, which the spec lets a user agent choose.</summary>
        public SvgTextPathMethod Method { get; set; } = SvgTextPathMethod.Align;

        /// <summary>Resolved <c>letter-spacing</c>, in user units - added to every glyph's own advance
        /// (see <c>SvgRenderer.LayoutGlyphs</c>), the same "per shown glyph" semantics HTML text uses.</summary>
        public double LetterSpacing { get; set; }

        /// <summary>Resolved <c>word-spacing</c>, in user units - added to a whitespace glyph's own
        /// advance, mirroring <see cref="LetterSpacing"/>.</summary>
        public double WordSpacing { get; set; }

        /// <summary>The combined GSUB/GPOS feature request (ligatures/caps/numeric/east-asian/explicit
        /// <c>font-feature-settings</c>/kerning) this run's text should shape with - resolved the same
        /// way HTML text's <c>DerivedStyle.ActualTextShapingFeatures</c> is, via the shared
        /// <see cref="Html.Utils.TextShapingFeatureResolver"/>.</summary>
        public ShapeSettings ShapingFeatures { get; set; } = ShapeSettings.Default;

        /// <summary>
        /// The CPAL palette <c>font-palette</c> selects for this run's color font (null: the font's default palette), resolved
        /// against the document's <c>@font-palette-values</c> the way HTML text's <c>DerivedStyle.ActualFontPalette</c> is.
        /// </summary>
        public FontPalette? Palette { get; set; }

        /// <summary>
        /// The font for one character of this run: <see cref="Font"/> when it covers the character, else the font-family list's next
        /// covering family or a system fallback. Null when the run has no font.
        /// </summary>
        public System.Func<System.Text.Rune, Font>? FontFor { get; set; }

        /// <summary>The resolved <c>text-decoration-thickness</c> in user units; null for <c>auto</c> (the fixed 1-unit line).</summary>
        public double? TextDecorationThickness { get; set; }

        /// <summary><c>text-decoration-thickness: from-font</c> - the decorator's font supplies the thickness.</summary>
        public bool TextDecorationThicknessFromFont { get; set; }

        /// <summary>The resolved <c>text-underline-offset</c> in user units (0 for <c>auto</c>); positive moves the underline away from the text.</summary>
        public double TextUnderlineOffset { get; set; }

        /// <summary><c>text-underline-position</c> keywords (<c>auto</c>, <c>from-font</c>, <c>under</c>); inherited.</summary>
        public string TextUnderlinePosition { get; set; } = "auto";

        /// <summary><c>text-decoration-skip-ink</c> (<c>auto</c>, <c>none</c>, <c>all</c>); inherited.</summary>
        public string TextDecorationSkipInk { get; set; } = "auto";

        /// <summary>The <c>text-shadow</c> layers (first listed on top); inherited. Empty for <c>none</c>.</summary>
        public IReadOnlyList<SvgTextShadow> TextShadows { get; set; } = [];

        /// <summary><c>paint-order</c> puts the stroke beneath the fill (SVG 2 §13.6): <c>stroke</c>, <c>stroke fill</c>, <c>markers stroke</c> ...; inherited.</summary>
        public bool StrokeFirst { get; set; }

        /// <summary><c>dominant-baseline</c> keyword in effect for this run (inherited): which baseline of its font sits at the text position.</summary>
        public string DominantBaseline { get; set; } = "auto";

        /// <summary><c>alignment-baseline</c> keyword (not inherited): which baseline of this run aligns to its parent's dominant baseline; <c>auto</c> aligns alphabetic baselines.</summary>
        public string AlignmentBaseline { get; set; } = "auto";

        /// <summary>The cumulative <c>baseline-shift</c> in user units (positive raises the run): this run's own shift plus its ancestors'.</summary>
        public double BaselineShift { get; set; }

        /// <summary>The enclosing text content element this run is nested in, or null for a <c>&lt;text&gt;</c> root.</summary>
        public SvgTextElement? ParentRun { get; set; }

        /// <summary>The <c>textLength</c> the run's characters are laid out to span, in user units; null when absent.</summary>
        public double? TextLength { get; set; }

        /// <summary><c>lengthAdjust</c>: <c>spacing</c> (the default) adjusts only the gaps between characters; <c>spacingAndGlyphs</c> is accepted but not applied.</summary>
        public string LengthAdjust { get; set; } = "spacing";

        /// <summary>Resolved <c>text-decoration-line</c> (space-separated <c>underline</c>/<c>overline</c>/
        /// <c>line-through</c>, or <c>none</c>) - this run's own value only, never inherited (CSS Text
        /// Decoration 3), unlike every other font/paint property this element carries.</summary>
        public string TextDecorationLine { get; set; } = "none";

        /// <summary>Resolved <c>text-decoration-style</c> (<c>solid</c>/<c>double</c>/<c>dotted</c>/
        /// <c>dashed</c>/<c>wavy</c>) - own value only, same as <see cref="TextDecorationLine"/>.</summary>
        public string TextDecorationStyle { get; set; } = "solid";

        /// <summary>Resolved <c>text-decoration-color</c> - null means <c>currentColor</c> (paint with
        /// the run's own resolved fill-adjacent context color at paint time).</summary>
        public PaintColor? TextDecorationColor { get; set; }

        /// <summary>Null when the resolved font family (and the library-wide default fallback) couldn't be found - the run then renders nothing rather than throwing, unlike ordinary HTML text.</summary>
        public Font? Font { get; set; }

        /// <summary>This run's own text and child runs, interleaved in document order.</summary>
        public List<SvgTextContentItem> Content { get; } = [];

        /// <summary>This run's own direct text only (the concatenation of its <see cref="SvgTextFragment"/> content), not its child spans' text.</summary>
        public string Text => Content.Count == 0 ? "" : string.Concat(Content.OfType<SvgTextFragment>().Select(f => f.Text));

        /// <summary>This run's child <c>&lt;tspan&gt;</c>/<c>&lt;tref&gt;</c>/<c>&lt;textPath&gt;</c> runs, in document order.</summary>
        public IEnumerable<SvgTextElement> Spans => Content.OfType<SvgTextSpan>().Select(s => s.Run);

        /// <summary>
        /// The referenced path's geometry when this run is a <c>&lt;textPath&gt;</c> (its <c>href</c>
        /// resolved to a <c>&lt;path&gt;</c> or a basic shape), else null. When set, the run's glyphs are
        /// placed along the path via arc-length positioning rather than on a straight baseline.
        /// </summary>
        public IReadOnlyList<PathSegment>? PathData { get; set; }

        /// <summary>The <c>startOffset</c> distance along the path where the run begins (default 0).</summary>
        public double StartOffset { get; set; }

        /// <summary>Whether <see cref="StartOffset"/> is a percentage of the path's total length (else a user-space length).</summary>
        public bool StartOffsetIsPercent { get; set; }
    }

    internal sealed class SvgCircleElement : SvgElement
    {
        public double Cx { get; set; }
        public double Cy { get; set; }
        public double R { get; set; }
    }

    internal sealed class SvgPolygonElement : SvgElement
    {
        public PaintPoint[] Points { get; set; } = [];
    }

    /// <summary>
    /// <c>&lt;polyline&gt;</c> - geometrically identical to <see cref="SvgPolygonElement"/> except its
    /// stroke never draws a closing segment back to the first point. Per spec the shape is still
    /// closed implicitly for fill purposes, so the renderer fills a closed copy of the geometry and
    /// strokes the open one.
    /// </summary>
    internal sealed class SvgPolylineElement : SvgElement
    {
        public PaintPoint[] Points { get; set; } = [];
    }

    internal sealed class SvgRectElement : SvgElement
    {
        public double X { get; set; }
        public double Y { get; set; }
        public double Width { get; set; }
        public double Height { get; set; }

        /// <summary>Corner radii, already defaulted (each to the other, per spec) and clamped to half the rect's width/height.</summary>
        public double Rx { get; set; }
        public double Ry { get; set; }
    }

    internal sealed class SvgEllipseElement : SvgElement
    {
        public double Cx { get; set; }
        public double Cy { get; set; }
        public double Rx { get; set; }
        public double Ry { get; set; }
    }

    /// <summary>An open, unclosed line segment - fill has no visible effect (zero area).</summary>
    internal sealed class SvgLineElement : SvgElement
    {
        public double X1 { get; set; }
        public double Y1 { get; set; }
        public double X2 { get; set; }
        public double Y2 { get; set; }
    }

    /// <summary>
    /// An <c>&lt;image&gt;</c> element, resolved into either <see cref="Image"/> for a raster payload
    /// or <see cref="NestedDocument"/> for an embedded <c>image/svg+xml</c> payload (mutually
    /// exclusive). A <c>data:</c> URI <c>href</c> is decoded in-memory during the synchronous
    /// <see cref="SvgTreeBuilder.Build"/>; a network URL or file-path href is fetched ahead of the
    /// build by <see cref="SvgTreeBuilder.PrefetchImageResourcesAsync"/> (the same async pipeline HTML
    /// <c>&lt;img&gt;</c> uses) and handed to the builder as a resolved map. An unresolvable href (no
    /// configured loader, missing resource, malformed payload) leaves both properties null and the
    /// element simply renders nothing.
    /// </summary>
    internal sealed class SvgImageElement : SvgElement
    {
        public double X { get; set; }
        public double Y { get; set; }
        public double Width { get; set; }
        public double Height { get; set; }
        public SvgPreserveAspectRatio PreserveAspectRatio { get; set; } = SvgPreserveAspectRatio.Default;
        public Image? Image { get; set; }
        public SvgDocument? NestedDocument { get; set; }

        /// <summary>How a raster payload's pixels are sampled, from the element's (inherited) <c>image-rendering</c>.</summary>
        public ImageSampling Sampling { get; set; } = ImageSampling.Automatic;

        /// <summary>Whether the image was read from another origin than the document's, so a picture drawn for a script leaves it out.</summary>
        public bool CrossOrigin { get; set; }
    }

    /// <summary>
    /// HTML content already laid out for a <c>&lt;foreignObject&gt;</c>, painted into SVG user space.
    /// Implemented by the HTML layer so the SVG layer never references it.
    /// </summary>
    internal interface ISvgForeignContent
    {
        /// <summary>
        /// Paints the content, clipped to its viewport, with its top-left corner at the current transform's
        /// origin and one user unit being one CSS pixel. Synchronous: all layout and resource loading already happened.
        /// </summary>
        void Paint(Canvas g);
    }

    /// <summary>
    /// A <c>&lt;foreignObject&gt;</c>: a (<see cref="X"/>, <see cref="Y"/>, <see cref="Width"/>,
    /// <see cref="Height"/>) viewport (it clips to it) holding laid-out HTML. Only built for an inline
    /// <c>&lt;svg&gt;</c> in an HTML document; elsewhere <see cref="SvgTreeBuilder"/> builds nothing for it.
    /// </summary>
    internal sealed class SvgForeignObjectElement : SvgElement
    {
        public double X { get; set; }
        public double Y { get; set; }
        public double Width { get; set; }
        public double Height { get; set; }
        public required ISvgForeignContent Content { get; init; }
    }

    /// <summary>
    /// A resolved <c>&lt;use&gt;</c> reference - <see cref="Target"/> holds the referenced element for
    /// the renderer to paint at this node's own position/attributes. <see cref="Width"/>/<see cref="Height"/>
    /// only have an effect when <see cref="Target"/> is a <see cref="SvgSymbolElement"/> or
    /// <see cref="SvgNestedSvgElement"/> (per spec, they're ignored for any other reference target).
    /// </summary>
    internal sealed class SvgUseElement : SvgElement
    {
        public double X { get; set; }
        public double Y { get; set; }
        public double? Width { get; set; }
        public double? Height { get; set; }
        public SvgElement? Target { get; set; }
    }

    /// <summary>
    /// A nested <c>&lt;svg&gt;</c> - establishes a new viewport/coordinate system at (<see cref="X"/>,
    /// <see cref="Y"/>) sized <see cref="Width"/>x<see cref="Height"/> (already defaulted to the
    /// enclosing viewport's size if not specified, per spec's 100% default).
    /// </summary>
    internal sealed class SvgNestedSvgElement : SvgElement
    {
        public double X { get; set; }
        public double Y { get; set; }
        public double Width { get; set; }
        public double Height { get; set; }
        public Rect? ViewBox { get; set; }
        public SvgPreserveAspectRatio PreserveAspectRatio { get; set; } = SvgPreserveAspectRatio.Default;
        public List<SvgElement> Children { get; } = [];
    }

    /// <summary>
    /// A <c>&lt;symbol&gt;</c> definition - never painted directly (like <c>&lt;defs&gt;</c> content),
    /// only through a <see cref="SvgUseElement"/> reference, which establishes the actual viewport
    /// (a symbol has no size of its own - unlike <see cref="SvgNestedSvgElement"/>, it gets sized
    /// entirely by the referencing <c>&lt;use&gt;</c>, defaulting to the current viewport's size).
    /// </summary>
    internal sealed class SvgSymbolElement : SvgElement
    {
        public Rect? ViewBox { get; set; }
        public SvgPreserveAspectRatio PreserveAspectRatio { get; set; } = SvgPreserveAspectRatio.Default;
        public List<SvgElement> Children { get; } = [];
    }

    /// <summary>
    /// A <c>&lt;marker&gt;</c> definition - never painted directly (like <c>&lt;defs&gt;</c> content),
    /// only through a shape's <c>marker-start</c>/<c>marker-mid</c>/<c>marker-end</c> reference (see
    /// <see cref="SvgDocument.Markers"/>). Not an <see cref="SvgElement"/> itself, matching
    /// <see cref="SvgGradient"/>/<see cref="SvgClipPath"/>'s precedent for pure definitions.
    /// </summary>
    internal sealed class SvgMarkerElement
    {
        public double RefX { get; set; }
        public double RefY { get; set; }

        /// <summary>Defaults per spec.</summary>
        public double MarkerWidth { get; set; } = 3;
        public double MarkerHeight { get; set; } = 3;

        public Rect? ViewBox { get; set; }
        public SvgPreserveAspectRatio PreserveAspectRatio { get; set; } = SvgPreserveAspectRatio.Default;

        /// <summary>True for <c>orient="auto"</c> or <c>"auto-start-reverse"</c> - rotate to match the attachment vertex's tangent direction, rather than a fixed <see cref="OrientAngle"/>.</summary>
        public bool OrientAuto { get; set; }

        /// <summary>True only for <c>orient="auto-start-reverse"</c> - like <see cref="OrientAuto"/>, but a marker placed at a shape's start vertex is additionally rotated 180 degrees.</summary>
        public bool OrientAutoStartReverse { get; set; }

        /// <summary>Fixed rotation in degrees, used when neither <see cref="OrientAuto"/> nor <see cref="OrientAutoStartReverse"/> is set.</summary>
        public double OrientAngle { get; set; }

        /// <summary>True (the spec default) for <c>markerUnits="strokeWidth"</c> - scale the marker by the host shape's stroke-width; false for <c>"userSpaceOnUse"</c> (no scaling).</summary>
        public bool MarkerUnitsStrokeWidth { get; set; } = true;

        public List<SvgElement> Children { get; } = [];
    }
}
