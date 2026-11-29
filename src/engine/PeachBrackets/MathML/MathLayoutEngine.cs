#region PeachPDF - A .NET library for rendering HTML to PDF
//
// The MathML Core layout algorithm: turns a MathNode tree into a positioned MathBox tree. Every
// structural measurement (fraction bars, radical rules, script shifts, stack gaps) comes from the
// resolved math font's OpenType MATH table (MathTable.cs) when it has one, scaled by
// sizePt / unitsPerEm * g.PixelsPerPoint - the exact formula PdfCanvasFont itself already uses for
// vertical metrics (see PdfCanvasFont.ScaleDesignUnits), so MathBox geometry lands in the same working
// unit space as everything else Canvas measures/draws in. A font with no MATH table falls back to
// fixed, TeX-book-derived approximate ratios (MathML Core's own documented fallback strategy for
// exactly this case) rather than refusing to lay the formula out at all.
//
// Deliberately out of scope for v1 (see the implementation plan's accepted-gap list): full
// operator-dictionary-driven inter-element spacing (this engine distinguishes only prefix/infix/
// postfix form, not per-character spacing rules), MathKernInfo-driven sub/superscript corner kerning,
// mpadded's relative size adjustments (rendered as a plain pass-through of its content), and
// menclose's notation decorations (content is laid out plainly, without the enclosing mark).
//
// Full MathML Core §5.3.2 glyph-assembly stretch construction IS implemented (see
// MathGlyphAssemblyShaper/SelectVerticalVariant): when no pre-sized MathVariants entry is tall enough,
// a taller shape is built from the font's GlyphAssembly parts by repeating its extender part(s) and
// distributing overlap, exactly like a real MathML implementation would - this was formerly a known
// v1 gap (only the largest pre-sized variant was ever used, clamping tall content), closed after
// checking that Chromium/WebKit/Firefox all implement the full algorithm.
//
#endregion

using PeachDrawing.Text.OpenType;
using System;
using System.Collections.Generic;
using System.Linq;
using PeachDrawing.Core;

namespace PeachBrackets.MathML
{
    internal static class MathLayoutEngine
    {
        public static MathBox Layout(MathDocument document, Canvas g)
        {
            var referenceFont = document.ResolveFont(Math.Max(document.Root.FontSizePt, 1));
            var metrics = new MathMetrics(
                referenceFont.HasMathTable ? referenceFont.MathTable : null,
                referenceFont.FontUnitsPerEm > 0 ? referenceFont.FontUnitsPerEm : 1000,
                g.PixelsPerPoint,
                document.ResolveFont,
                g,
                document.RootFonts,
                document.RootFontSizePt ?? document.Root.FontSizePt)
            {
                RightToLeft = document.RightToLeft,
                FallbackFont = document.ResolveFallbackFont,
                Viewport = document.Viewport,
            };

            var root = LayoutNode(document.Root, metrics, null, isRoot: true);

            // The <math> element is a grouping element: it puts the spacing of an embellished operator around it even when it is its only child.
            if (document.Root is not MathRowNode && MathOperators.CoreOperator(document.Root) is { } core)
            {
                var (left, right) = OperatorSpace(MathOperators.PropertiesOf(core), metrics);
                root = new MathBox
                {
                    InlineSize = root.InlineSize + left + right,
                    Ascent = root.Ascent,
                    Descent = root.Descent,
                    Children = [new MathPositionedBox(root, left, 0)],
                    PaintColor = root.PaintColor,
                };
            }

            return root;
        }

        /// <summary>The effective point size for <paramref name="node"/>, applying MathML Core's
        /// scriptlevel-driven scaling on top of its own (mathsize-chain-resolved) base size. Level 1
        /// uses <c>ScriptPercentScaleDown</c>; level 2 and beyond additionally applies
        /// <c>ScriptScriptPercentScaleDown</c> once and stops shrinking further (matching TeX's
        /// scriptstyle/scriptscriptstyle - there is no level-3-and-beyond further reduction in either
        /// TeX or any mainstream MathML implementation).</summary>
        static double EffectiveSizePt(MathNode node, MathMetrics metrics)
        {
            if (node.ExplicitFontSize)
                return Math.Max(node.FontSizePt, 1);

            var ratio = node.ScriptLevel switch
            {
                <= 0 => 1.0,
                1 => metrics.ScriptPercentScaleDown,
                _ => metrics.ScriptPercentScaleDown * metrics.ScriptScriptPercentScaleDown,
            };
            return Math.Max(node.FontSizePt * ratio, 1);
        }

        // Whether the node is set right to left: its element's direction, or the nearest enclosing element's.
        static bool IsRightToLeft(MathNode node, MathMetrics metrics)
        {
            for (var n = node; n is not null; n = n.Parent)
            {
                if (n.Origin is { } origin)
                    return origin.Direction.Value == PeachBrackets.Css.DirectionMode.Rtl;
            }

            return metrics.RightToLeft;
        }

        // The box with what it holds reflected across its middle: each part stays the same, and takes the place its mirror image had.
        static MathBox Mirrored(MathBox box) => new()
        {
            InlineSize = box.InlineSize,
            Ascent = box.Ascent,
            Descent = box.Descent,
            ItalicCorrection = box.ItalicCorrection,
            Children = [.. box.Children.Select(c => c with { X = box.InlineSize - c.X - c.Box.InlineSize })],
            Node = box.Node,
            Invisible = box.Invisible,
            Hidden = box.Hidden,
            Margin = box.Margin,
            PaintKind = box.PaintKind,
            Text = box.Text,
            Font = box.Font,
            RuleX = box.PaintKind == MathPaintKind.Rule ? box.InlineSize - box.RuleX - box.RuleWidth : box.RuleX,
            RuleY = box.RuleY,
            RuleWidth = box.RuleWidth,
            RuleHeight = box.RuleHeight,
            Glyphs = box.Glyphs,
            PaintColor = box.PaintColor,
        };

        static MathBox LayoutNode(MathNode node, MathMetrics metrics, StretchConstraint? constraint = null, bool isRoot = false)
        {
            if (node.FontResolver is { } ownFont)
                metrics = metrics.ForFont(ownFont, node.FontSizePt, node.FallbackResolver);

            var box = LayoutNodeCore(node, metrics, constraint, isRoot);
            if (box.Node is null)
            {
                // Laid out as it reads from the left; in a right-to-left formula what it holds is set from the right, so the parts trade places.
                if (box.Children.Count > 0 && IsRightToLeft(node, metrics))
                    box = Mirrored(box);
                box.Node = node;
            }
            else if (!ReferenceEquals(box.Node, node))
            {
                // The box is another node's (merror and menclose lay out as what they hold): this node's element is that box too.
                var shared = box.Node.SharedOrigins ??= [];
                if (node.Origin is { } origin && !shared.Contains(origin) && !ReferenceEquals(box.Node.Origin, origin))
                    shared.Add(origin);
                if (node.SharedOrigins is { } more)
                    shared.AddRange(more.Where(m => !shared.Contains(m)));
            }

            if (node.Origin is { } styled && styled.Visibility.Value != PeachBrackets.Css.Visibility.Visible)
                box.Hidden = true;

            return node.Origin is { } element ? WithBoxModel(box, node, element, metrics) : box;
        }

        /// <summary>
        /// Puts an element's own margin, border and padding around what it laid out (MathML Core: every element is a CSS box). The wrapper shares the content's
        /// baseline, so what is inside does not move relative to it; the element's rectangle is the wrapper less its margin.
        /// </summary>
        static MathBox WithBoxModel(MathBox content, MathNode node, Html.Dom.CssBox element, MathMetrics metrics)
        {
            // The box's own lengths are in layout units, which is what a MathBox is measured in (see MathMetrics: points times the canvas's pixels per point).
            var unitsPerPoint = element.HtmlContainer?.RenderContext?.LayoutUnitsPerPoint ?? 1.0;
            var marginTop = element.ActualMarginTop;
            var marginRight = element.ActualMarginRight;
            var marginBottom = element.ActualMarginBottom;
            var marginLeft = element.ActualMarginLeft;
            var insetTop = element.ActualBorderTopWidth + element.ActualPaddingTop;
            var insetRight = element.ActualBorderRightWidth + element.ActualPaddingRight;
            var insetBottom = element.ActualBorderBottomWidth + element.ActualPaddingBottom;
            var insetLeft = element.ActualBorderLeftWidth + element.ActualPaddingLeft;

            // The border box the element asked for: width and height (box-sizing says what they measure), then min and max, each over what its content
            // laid out; a percentage or auto asks for nothing. The content sits at the start of it, whatever the size.
            double? Declared(string? css, double included) =>
                css is { Length: > 0 } && Html.Dom.CssLayoutEngine.TryResolveLength(new Html.Dom.CssLength(css), element, unitsPerPoint, out var units) ? units + included : null;

            var includedWidth = element.ActualBoxSizeIncludedWidth;
            var includedHeight = element.ActualBoxSizeIncludedHeight;
            // Size containment (css-contain-2 3.1) makes what the content holds count for nothing in an axis: its size is the contain-intrinsic size, or none.
            var containedWidth = element.AppliesSizeContainmentInAxis(widthAxis: true) ? element.ContainIntrinsicLength(widthAxis: true) ?? 0 : (double?)null;
            var containedHeight = element.AppliesSizeContainmentInAxis(widthAxis: false) ? element.ContainIntrinsicLength(widthAxis: false) ?? 0 : (double?)null;
            var width = Declared(element.Width, includedWidth) ?? (containedWidth ?? content.InlineSize) + insetLeft + insetRight;
            var height = Declared(element.Height, includedHeight) ?? (containedHeight ?? content.Ascent + content.Descent) + insetTop + insetBottom;
            if (Declared(element.MaxWidth, includedWidth) is { } maxWidth) width = Math.Min(width, maxWidth);
            if (Declared(element.MinWidth, includedWidth) is { } minWidth) width = Math.Max(width, minWidth);
            if (Declared(element.MaxHeight, includedHeight) is { } maxHeight) height = Math.Min(height, maxHeight);
            if (Declared(element.MinHeight, includedHeight) is { } minHeight) height = Math.Max(height, minHeight);

            // The bar of a fraction takes the whole width of its element's content box, wider than what it holds: the parts stay centered on it.
            if (node is MathFractionNode && content.PaintKind == MathPaintKind.Rule && width - insetLeft - insetRight > content.InlineSize)
                content = Widened(content, width - insetLeft - insetRight);

            var natural = content.Ascent + content.Descent + insetTop + insetBottom;
            if (marginTop == 0 && marginRight == 0 && marginBottom == 0 && marginLeft == 0 && insetTop == 0 && insetRight == 0 && insetBottom == 0 && insetLeft == 0
                && width == content.InlineSize && height == natural)
                return content;

            // A fraction or an element with limits keeps its content centered on the middle of its box, wider or narrower than it; the others set it at the start.
            var contentX = node is MathFractionNode or MathUnderOverNode
                ? marginLeft + insetLeft + (width - insetLeft - insetRight - content.InlineSize) / 2
                : IsRightToLeft(node, metrics) ? marginLeft + width - insetRight - content.InlineSize : marginLeft + insetLeft;

            // The baseline stays where the content has it from the top, even in a box too short to hold the content: what does not fit overflows.
            var ascent = content.Ascent + insetTop;
            return new MathBox
            {
                InlineSize = width + marginLeft + marginRight,
                Ascent = ascent + marginTop,
                Descent = height - ascent + marginBottom,
                ItalicCorrection = content.ItalicCorrection,
                Children = [new MathPositionedBox(content, contentX, 0)],
                PaintColor = node.PaintColor,
                Node = node,
                Margin = (marginTop, marginRight, marginBottom, marginLeft),
            };
        }

        // The box made wider, as the box of a fraction is by its element's width: the bar spans it and the parts stay centered.
        static MathBox Widened(MathBox box, double inlineSize)
        {
            var shift = (inlineSize - box.InlineSize) / 2;
            return new MathBox
            {
                InlineSize = inlineSize,
                Ascent = box.Ascent,
                Descent = box.Descent,
                ItalicCorrection = box.ItalicCorrection,
                Children = [.. box.Children.Select(c => c with { X = c.X + shift })],
                Node = box.Node,
                Invisible = box.Invisible,
                Hidden = box.Hidden,
                Margin = box.Margin,
                PaintKind = box.PaintKind,
                Text = box.Text,
                Font = box.Font,
                RuleX = 0,
                RuleY = box.RuleY,
                RuleWidth = inlineSize,
                RuleHeight = box.RuleHeight,
                Glyphs = box.Glyphs,
                PaintColor = box.PaintColor,
            };
        }

        static MathBox LayoutNodeCore(MathNode node, MathMetrics metrics, StretchConstraint? constraint, bool isRoot) => node switch
        {
            MathRowNode row => LayoutRow(row, metrics, constraint, isRoot),
            MathTokenNode token => LayoutToken(token, metrics, constraint),
            MathFractionNode frac => LayoutFraction(frac, metrics, constraint),
            MathRadicalNode rad => LayoutRadical(rad, metrics),
            MathScriptNode script => LayoutScript(script, metrics, constraint),
            MathUnderOverNode uo => LayoutUnderOver(uo, metrics, constraint),
            MathMultiscriptsNode ms => LayoutMultiscripts(ms, metrics, constraint),
            MathTableNode table => LayoutTable(table, metrics),
            MathSpaceNode space => LayoutSpace(space, metrics),
            MathPhantomNode phantom => LayoutPhantom(phantom, metrics, constraint),
            MathPaddedNode padded => LayoutPadded(padded, metrics, constraint),
            MathEncloseNode enclose => LayoutNode(enclose.Content, metrics),
            MathErrorNode error => LayoutNode(error.Content, metrics, constraint),
            MathTableCellNode cell => LayoutCell(cell, metrics),
            _ => throw new InvalidOperationException($"Unhandled MathNode type '{node.GetType().Name}'."),
        };

        // A table cell is laid out as a row (MathML Core 3.5.3): an embellished operator that is all it holds gets its spacing, as it does in the math element.
        static MathBox LayoutCell(MathTableCellNode cell, MathMetrics metrics)
        {
            var content = LayoutNode(cell.Content, metrics);
            if (cell.Content is MathRowNode || MathOperators.CoreOperator(cell.Content) is not { } core)
                return content;

            var (left, right) = OperatorSpace(MathOperators.PropertiesOf(core), metrics);
            return new MathBox
            {
                InlineSize = content.InlineSize + left + right,
                Ascent = content.Ascent,
                Descent = content.Descent,
                Children = [new MathPositionedBox(content, left, 0)],
                PaintColor = content.PaintColor,
            };
        }

        // ---- mrow, and inter-element spacing ------------------------------------------------------

        /// <summary>
        /// A row (MathML Core 3.3.1.2): its children laid out one after the other, an embellished operator among them given its spacing, and a
        /// stretchy one stretched along the block axis to cover the ink of the rest (3.3.1.1). A row that is itself an embellished operator leaves
        /// its spacing to the row around it, unless it is the <c>math</c> element.
        /// </summary>
        static MathBox LayoutRow(MathRowNode row, MathMetrics metrics, StretchConstraint? constraint = null, bool isRoot = false)
        {
            var children = row.Children;
            var built = new (MathNode Source, MathBox Box)[children.Count];

            if (constraint is { } given)
            {
                // The row is an embellished operator asked to stretch: its one embellished child takes the constraint, the rest are laid out as they are.
                // What the rest of this row holds counts too: the operator covers it as well as what the enclosing row asked for.
                var carrier = MathOperators.EmbellishingChild(row);
                var wanted = given;
                for (int i = 0; i < children.Count; i++)
                {
                    if (ReferenceEquals(children[i], carrier)) continue;
                    var box = LayoutNode(children[i], metrics);
                    built[i] = (children[i], box);
                    wanted = wanted with { Ascent = Math.Max(wanted.Ascent, box.Ascent), Descent = Math.Max(wanted.Descent, box.Descent) };
                }

                for (int i = 0; i < children.Count; i++)
                {
                    if (ReferenceEquals(children[i], carrier))
                        built[i] = (children[i], LayoutNode(children[i], metrics, wanted));
                }
            }
            else
            {
                var stretches = children.Select(StretchesAlongTheBlockAxis).ToArray();
                double ascent = 0, descent = 0;
                for (int i = 0; i < children.Count; i++)
                {
                    if (stretches[i]) continue;
                    var box = LayoutNode(children[i], metrics);
                    built[i] = (children[i], box);
                    ascent = Math.Max(ascent, box.Ascent);
                    descent = Math.Max(descent, box.Descent);
                }

                // With nothing else in the row to cover, the operators cover the largest of themselves, each at its natural size.
                if (stretches.All(x => x) && children.Count > 0)
                {
                    for (int i = 0; i < children.Count; i++)
                    {
                        var natural = LayoutNode(children[i], metrics);
                        var extent = UnstretchedExtent(children[i], natural, metrics);
                        ascent = Math.Max(ascent, extent.Ascent);
                        descent = Math.Max(descent, extent.Descent);
                    }
                }

                var wanted = new StretchConstraint(ascent, descent);
                for (int i = 0; i < children.Count; i++)
                {
                    if (stretches[i])
                        built[i] = (children[i], LayoutNode(children[i], metrics, wanted));
                }
            }

            var addSpace = isRoot || MathOperators.CoreOperator(row) is null;
            return AssembleRow(built, row, metrics, addSpace);
        }

        /// <summary>
        /// How far an operator that is asked to stretch reaches above and below the baseline before it is stretched: its glyph's own ink when its core is one
        /// character the font has an outline for (the size its percentages and the targets of the other operators are of), else the box it was laid out in.
        /// </summary>
        static (double Ascent, double Descent) UnstretchedExtent(MathNode child, MathBox natural, MathMetrics metrics)
        {
            if (MathOperators.CoreOperator(child) is { } core && SingleCharacter(core.Text))
            {
                var sizePt = EffectiveSizePt(core, metrics);
                var font = metrics.ResolveFont(sizePt);
                if (System.Text.Rune.TryGetRuneAt(GlyphText(core, metrics), 0, out var rune)
                    && InkExtent(font, (ushort)font.GetGlyphIndex(rune), sizePt / font.FontUnitsPerEm * metrics.PixelsPerPoint) is { } ink)
                    return (Math.Min(natural.Ascent, ink.Ascent), Math.Min(natural.Descent, Math.Max(0, ink.Descent)));
            }

            return (natural.Ascent, natural.Descent);
        }

        /// <summary>Whether a child of a row is an embellished operator whose core is stretchy and stretches along the block axis.</summary>
        static bool StretchesAlongTheBlockAxis(MathNode child) =>
            MathOperators.CoreOperator(child) is { } core && MathOperators.PropertiesOf(core) is { Stretchy: true, InlineAxis: false } && SingleCharacter(core.Text);

        /// <summary>Whether a child is an embellished operator whose core is stretchy and stretches along the inline axis.</summary>
        static bool StretchesAlongTheInlineAxis(MathNode child) =>
            MathOperators.CoreOperator(child) is { } core && MathOperators.PropertiesOf(core) is { Stretchy: true, InlineAxis: true } && SingleCharacter(core.Text);

        static bool SingleCharacter(string text) =>
            text.Length > 0 && System.Text.Rune.TryGetRuneAt(text, 0, out var rune) && rune.Utf16SequenceLength == text.Length;

        static MathBox AssembleRow(IReadOnlyList<(MathNode Source, MathBox Box)> built, MathNode owner, MathMetrics metrics, bool addSpace)
        {
            double x = 0, ascent = 0, descent = 0;
            var children = new List<MathPositionedBox>(built.Count);

            for (int i = 0; i < built.Count; i++)
            {
                var (source, box) = built[i];
                var (left, right) = addSpace && MathOperators.CoreOperator(source) is { } core
                    ? OperatorSpace(MathOperators.PropertiesOf(core), metrics)
                    : (0.0, 0.0);
                x += left;
                children.Add(new MathPositionedBox(box, x, 0));
                x += box.InlineSize;
                ascent = Math.Max(ascent, box.Ascent);
                descent = Math.Max(descent, box.Descent);
                x += right;
            }

            return new MathBox
            {
                InlineSize = x,
                Ascent = ascent,
                Descent = descent,
                Children = children,
                PaintColor = owner.PaintColor,
            };
        }

        /// <summary>
        /// The space an embellished operator takes before and after itself: each an attribute of the core operator or its dictionary entry, a percentage being of
        /// the dictionary's value, in the core operator's own font.
        /// </summary>
        static (double Left, double Right) OperatorSpace(OperatorProperties props, MathMetrics metrics)
        {
            var sizePt = EffectiveSizePt(props.Core, metrics);

            double Resolve(MathLength declared, MathLength dictionary) =>
                declared.Unit == MathLengthUnit.Percent
                    ? metrics.Length(dictionary, sizePt) * declared.Value / 100.0
                    : metrics.Length(declared, sizePt);

            // On the grid of a 64th of a CSS pixel that browsers lay out on, so that 5/18 em and 0.27777em, which differ by less than anything visible, are the same space.
            var grid = 0.75 * metrics.PixelsPerPoint / 64;
            double OnGrid(double value) => Math.Round(value / grid) * grid;

            return (Math.Max(0, OnGrid(Resolve(props.LSpace, props.DictionaryLSpace))), Math.Max(0, OnGrid(Resolve(props.RSpace, props.DictionaryRSpace))));
        }

        // ---- token elements ------------------------------------------------------------------------

        /// <summary>
        /// A token. An operator of one character may stretch along the block axis to the size it is asked to (MathML Core 3.2.4.3, 3.3.1.1) or, when it is a
        /// large operator in display style, take the glyph variant that is tall enough for a display operator; anything else is its text.
        /// </summary>
        static MathBox LayoutToken(MathTokenNode token, MathMetrics metrics, StretchConstraint? constraint = null)
        {
            // A token that holds HTML is one box as wide as the box layout made that content. Its height is that of the ink of its text, as a token's is (MathML Core 3.1.1.1:
            // the box a browser makes of the characters), and the content is drawn with the baseline of its first line on the token's; with no text the box is the content's own.
            if (token.HtmlSize is { } html && !token.HtmlUniform)
            {
                var sizePt = EffectiveSizePt(token, metrics);
                var inkFont = metrics.ResolveFont(sizePt);
                var (inkAscent, inkDescent) = token.HtmlInline && token.Text.Length > 0 && TextInk(token.Text, inkFont, sizePt, metrics) is { } inkOfText
                    ? inkOfText
                    : (html.Baseline, Math.Max(0, html.Height - html.Baseline));

                return new MathBox
                {
                    InlineSize = html.Width,
                    Ascent = inkAscent,
                    Descent = inkDescent,
                    Children = [],
                    PaintColor = token.PaintColor,
                };
            }

            if (token.Kind == MathTokenKind.Operator && SingleCharacter(token.Text))
            {
                var props = MathOperators.PropertiesOf(token);
                if (props.Stretchy && !props.InlineAxis && constraint is { Inline: null } asked && StretchAlongTheBlockAxis(token, props, asked, metrics) is { } stretched)
                    return stretched;
                if (props.Stretchy && props.InlineAxis && constraint is { Inline: { } width } && StretchAlongTheInlineAxis(token, props, width, metrics) is { } widened)
                    return widened;
                if (props.LargeOp && token.DisplayStyle && LargeOperator(token, metrics) is { } large)
                    return large;
            }

            return PlainToken(token, metrics);
        }

        // The characters an operator is drawn with: in a right-to-left formula one that has a mirror image (a brace, a parenthesis, an integral) is drawn as that
        // (MathML Core 3.2.4.1); what the operator dictionary and the stretchy variants are looked up with is the character the author wrote.
        static string GlyphText(MathTokenNode token, MathMetrics metrics)
        {
            if (token.Kind != MathTokenKind.Operator || token.Text.Length == 0 || !IsRightToLeft(token, metrics))
                return token.Text;

            var mirrored = new System.Text.StringBuilder(token.Text.Length);
            foreach (var rune in token.Text.EnumerateRunes())
                mirrored.Append(PeachDrawing.Text.Unicode.Bidi.TryGetMirror(rune, out var mirror) ? mirror.ToString() : rune.ToString());

            return mirrored.ToString();
        }

        static MathBox PlainToken(MathTokenNode token, MathMetrics metrics)
        {
            var sizePt = EffectiveSizePt(token, metrics);
            var font = metrics.ResolveFont(sizePt);
            // An operator that is a hyphen-minus is drawn as the minus sign (MathML Core 3.2.4), which is the character the fonts draw as a minus.
            var text = token is { Kind: MathTokenKind.Operator, Text: "-" } ? "−" : GlyphText(token, metrics);
            if (metrics.FallbackFont is not null && FallbackRuns(text, font, sizePt, metrics) is { } runs)
                return TokenOfRuns(token, runs, font, metrics);

            var size = metrics.Graphics.MeasureString(text, font);
            var (inkAscent, inkDescent) = text.Length == 0 ? (0.0, 0.0) : TextInk(text, font, sizePt, metrics) ?? (font.Ascent, Math.Max(0, font.Height - font.Ascent));

            return new MathBox
            {
                // The token reaches as far right as its ink does when the last glyph hangs past its advance (an italic f), so what is set beside it does not
                // overlap it: the way Gecko sets a token (its bounding metrics, not its advance).
                InlineSize = Math.Max(size.Width, TextInkRight(text, font, sizePt, metrics, size.Width) ?? 0),
                Ascent = inkAscent,
                Descent = inkDescent,
                Children = [],
                PaintKind = MathPaintKind.Text,
                Text = text,
                Font = font,
                PaintColor = token.PaintColor,
            };
        }

        /// <summary>
        /// How far right the ink of <paramref name="text"/> reaches from its start, slant of a synthesized oblique included; null when the last glyph has no outline.
        /// Only the last glyph is asked: the ink of an earlier one is covered by the glyphs after it, and a hang to the left is not widened for.
        /// </summary>
        static double? TextInkRight(string text, Font font, double sizePt, MathMetrics metrics, double advance)
        {
            if (font.FontUnitsPerEm <= 0 || text.Length == 0 || font.Typeface is not { } typeface)
                return null;

            var last = text.EnumerateRunes().Last();
            if (!typeface.TryGetOutline((ushort)font.GetGlyphIndex(last), out var outline) || outline.IsEmpty)
                return null;

            var scale = sizePt / font.FontUnitsPerEm * metrics.PixelsPerPoint;
            // The slant the canvases draw a faked italic with: the declared oblique angle's, else their default.
            var sinus = (font.SyntheticStyle & PeachDrawing.Text.SyntheticStyle.Italic) != 0 ? font.ObliqueSkewSinus ?? TextMeasurement.ItalicSkewAngleSinus : 0;
            var tan = sinus is > 0 and < 1 ? sinus / Math.Sqrt(1 - (sinus * sinus)) : 0;
            var lastAdvance = font.GetGlyphAdvanceWidthDesignUnits(font.GetGlyphIndex(last)) * scale;
            var start = advance - lastAdvance;

            var right = double.MinValue;
            foreach (var contour in outline.Contours)
            {
                void Include(double x, double y) => right = Math.Max(right, x + (Math.Max(0, y) * tan));
                Include(contour.Start.X, contour.Start.Y);
                foreach (var segment in contour.Segments)
                {
                    Include(segment.End.X, segment.End.Y);
                    if (segment.IsCubic)
                    {
                        Include(segment.Control1.X, segment.Control1.Y);
                        Include(segment.Control2.X, segment.Control2.Y);
                    }
                }
            }

            return right == double.MinValue ? null : start + (right * scale);
        }

        /// <summary>
        /// Splits token text into runs by the font that draws each: the formula's own font where it has the glyph, else the font that covers the character
        /// (the next family of the stack, else any the host knows). Null when the font has every glyph, or no character needs a different one.
        /// </summary>
        static List<(string Text, Font Font)>? FallbackRuns(string text, Font font, double sizePt, MathMetrics metrics)
        {
            var runs = new List<(string Text, Font Font)>();
            var needed = false;
            var start = 0;
            var index = 0;
            var current = font;
            foreach (var rune in text.EnumerateRunes())
            {
                var chosen = font.HasGlyph(rune) || System.Text.Rune.IsWhiteSpace(rune) || rune.Value < 0x20
                    ? font
                    : metrics.FallbackFont!(sizePt, rune) ?? font;
                needed |= !ReferenceEquals(chosen, font);

                if (!ReferenceEquals(chosen, current))
                {
                    if (index > start)
                        runs.Add((text[start..index], current));
                    start = index;
                    current = chosen;
                }

                index += rune.Utf16SequenceLength;
            }

            if (!needed)
                return null;

            runs.Add((text[start..], current));
            return runs;
        }

        /// <summary>A token drawn in several fonts: one box per run side by side on the token's baseline, as tall and deep as the ink of the tallest and deepest of them, as a token of one font is.</summary>
        static MathBox TokenOfRuns(MathTokenNode token, List<(string Text, Font Font)> runs, Font primary, MathMetrics metrics)
        {
            var sizePt = EffectiveSizePt(token, metrics);
            var children = new List<MathPositionedBox>();
            double x = 0, ascent = 0, descent = 0, inkRight = 0;
            var anyInk = false;
            foreach (var (runText, runFont) in runs)
            {
                var width = metrics.Graphics.MeasureString(runText, runFont).Width;
                var (runAscent, runDescent) = TextInk(runText, runFont, sizePt, metrics) ?? (runFont.Ascent, Math.Max(0, runFont.Height - runFont.Ascent));
                children.Add(new MathPositionedBox(new MathBox
                {
                    InlineSize = width,
                    Ascent = runAscent,
                    Descent = runDescent,
                    Children = [],
                    PaintKind = MathPaintKind.Text,
                    Text = runText,
                    Font = runFont,
                    PaintColor = token.PaintColor,
                }, x, 0));
                inkRight = Math.Max(inkRight, x + (TextInkRight(runText, runFont, sizePt, metrics, width) ?? 0));
                x += width;
                ascent = anyInk ? Math.Max(ascent, runAscent) : runAscent;
                descent = anyInk ? Math.Max(descent, runDescent) : runDescent;
                anyInk = true;
            }

            return new MathBox
            {
                InlineSize = Math.Max(x, inkRight),
                Ascent = ascent,
                Descent = descent,
                Children = children,
                PaintColor = token.PaintColor,
            };
        }

        /// <summary>
        /// Stretches a one-character operator along the inline axis to cover <paramref name="target"/> (MathML Core 3.2.4.3 for an operator of an <c>munder</c>,
        /// <c>mover</c> or <c>munderover</c>): the target held between <c>minsize</c> and <c>maxsize</c>, and the glyph the horizontal variant or assembly of that
        /// size. Null when the font has no horizontal construction for it.
        /// </summary>
        static MathBox? StretchAlongTheInlineAxis(MathTokenNode token, OperatorProperties props, double target, MathMetrics metrics)
        {
            var sizePt = EffectiveSizePt(token, metrics);
            var font = metrics.ResolveFont(sizePt);
            var mathTable = font.MathTable;
            if (mathTable is null || !System.Text.Rune.TryGetRuneAt(GlyphText(token, metrics), 0, out var rune))
                return null;

            var natural = PlainToken(token, metrics);
            double SizeOf(MathLength length) =>
                length.Unit == MathLengthUnit.Percent ? length.Value / 100.0 * natural.InlineSize : metrics.Length(length, sizePt);

            var minSize = Math.Max(0, props.MinSize is { } min ? SizeOf(min) : 0);
            var maxSize = props.MaxSize is { } max ? Math.Max(SizeOf(max), minSize) : double.PositiveInfinity;
            var size = Math.Min(Math.Max(target, minSize), maxSize);

            var glyphId = (ushort)font.GetGlyphIndex(rune);
            if (SelectVariant(mathTable, glyphId, size, sizePt, metrics, horizontal: true) is not { } chosen)
                return null;

            var scale = sizePt / font.FontUnitsPerEm * metrics.PixelsPerPoint;
            double ascent = 0, descent = 0;
            foreach (var part in chosen.Parts)
            {
                if (InkExtent(font, part.GlyphId, scale) is { } ink)
                {
                    ascent = Math.Max(ascent, ink.Ascent);
                    descent = Math.Max(descent, ink.Descent);
                }
            }

            return new MathBox
            {
                InlineSize = chosen.SizeDesignUnits * scale,
                Ascent = ascent,
                Descent = descent,
                Children = [],
                PaintKind = MathPaintKind.Glyphs,
                Font = font,
                Glyphs = chosen.IsAssembly
                    ? [.. chosen.Parts.Select(p => new MathPositionedGlyph(p.GlyphId, p.OffsetDesignUnits * scale, 0))]
                    : [new MathPositionedGlyph(chosen.Parts[0].GlyphId, 0, 0)],
                PaintColor = token.PaintColor,
            };
        }

        /// <summary>
        /// Stretches a one-character operator along the block axis to cover what it is asked to (MathML Core 3.3.1.1, "Layout of operators" step 2): the size is
        /// the constraint, centered on the math axis when the operator is symmetric, then held between <c>minsize</c> and <c>maxsize</c>, and the glyph is the
        /// variant or assembly of that size, centered on the middle of it. Null when the font has no vertical construction for it.
        /// </summary>
        static MathBox? StretchAlongTheBlockAxis(MathTokenNode token, OperatorProperties props, StretchConstraint constraint, MathMetrics metrics)
        {
            var sizePt = EffectiveSizePt(token, metrics);
            var font = metrics.ResolveFont(sizePt);
            var mathTable = font.MathTable;
            if (mathTable is null || !System.Text.Rune.TryGetRuneAt(GlyphText(token, metrics), 0, out var rune))
                return null;

            var natural = PlainToken(token, metrics);
            // The unstretched size is the glyph's own (its ink), which percentages of minsize and maxsize are of, not the line the text would be set in.
            var baseGlyph = (ushort)font.GetGlyphIndex(rune);
            var baseVariant = mathTable.Variants.GetVerticalConstruction(baseGlyph)?.Variants.FirstOrDefault(v => v.GlyphId == baseGlyph);
            var naturalHeight = baseVariant is { AdvanceMeasurement: > 0 } measured
                ? measured.AdvanceMeasurement * sizePt / font.FontUnitsPerEm * metrics.PixelsPerPoint
                : InkExtent(font, baseGlyph, sizePt / font.FontUnitsPerEm * metrics.PixelsPerPoint) is { } ink ? ink.Ascent + ink.Descent : natural.Ascent + natural.Descent;
            var axis = metrics.AxisHeight(sizePt);

            double ascent, descent;
            if (props.Symmetric)
            {
                var half = Math.Max(constraint.Ascent - axis, constraint.Descent + axis);
                ascent = half + axis;
                descent = half - axis;
            }
            else
            {
                ascent = constraint.Ascent;
                descent = constraint.Descent;
            }

            double SizeOf(MathLength length) =>
                length.Unit == MathLengthUnit.Percent ? length.Value / 100.0 * naturalHeight : metrics.Length(length, sizePt);

            var minSize = Math.Max(0, props.MinSize is { } min ? SizeOf(min) : naturalHeight);
            var maxSize = props.MaxSize is { } max ? Math.Max(SizeOf(max), minSize) : double.PositiveInfinity;

            var total = ascent + descent;
            if (total <= 0 && props.MinSize is not null && minSize > 0)
            {
                // A target of no size is taken as minsize split in two around the middle (MathML Core 3.2.4.3), which is the math axis.
                ascent = (minSize / 2) + axis;
                descent = minSize - ascent;
                total = minSize;
            }

            // Nothing to cover: the operator is not stretched, and is laid out as it would be without being asked.
            if (total <= 0)
                return null;

            if (total < minSize)
            {
                ascent = Math.Max(0, ascent - axis) * minSize / total + axis;
                descent = minSize - ascent;
            }
            else if (total > maxSize)
            {
                ascent = Math.Max(0, ascent - axis) * maxSize / total + axis;
                descent = maxSize - ascent;
            }

            var glyphId = (ushort)font.GetGlyphIndex(rune);
            if (SelectVerticalVariant(mathTable, glyphId, ascent + descent, sizePt, metrics) is not { } chosen)
                return null;

            var scale = sizePt / font.FontUnitsPerEm * metrics.PixelsPerPoint;
            var halfGlyph = chosen.SizeDesignUnits * scale / 2;
            var center = (ascent - descent) / 2;
            var inlineSize = chosen.AdvanceWidthDesignUnits > 0
                ? chosen.AdvanceWidthDesignUnits * scale
                : metrics.Graphics.MeasureString(GlyphText(token, metrics), font).Width;

            return new MathBox
            {
                InlineSize = inlineSize,
                Ascent = center + halfGlyph,
                Descent = halfGlyph - center,
                Children = [],
                PaintKind = MathPaintKind.Glyphs,
                Font = font,
                Glyphs = PositionStretchedGlyphs(chosen, halfGlyph - center, scale, font, center),
                PaintColor = token.PaintColor,
            };
        }

        /// <summary>
        /// A large operator in display style (MathML Core 3.2.4.3 step 3): the smallest vertical variant at least <c>DisplayOperatorMinHeight</c> tall, else the
        /// largest one, centered on the math axis. Null when the font has none.
        /// </summary>
        static MathBox? LargeOperator(MathTokenNode token, MathMetrics metrics)
        {
            var sizePt = EffectiveSizePt(token, metrics);
            var font = metrics.ResolveFont(sizePt);
            var mathTable = font.MathTable;
            if (mathTable is null || !System.Text.Rune.TryGetRuneAt(GlyphText(token, metrics), 0, out var rune))
                return null;

            var glyphId = (ushort)font.GetGlyphIndex(rune);
            var construction = mathTable.Variants.GetVerticalConstruction(glyphId);
            if (construction is null || construction.Variants.Count == 0)
                return null;

            var wanted = mathTable.Constants.DisplayOperatorMinHeight;
            var variant = construction.Variants.FirstOrDefault(v => v.GlyphId != glyphId && v.AdvanceMeasurement >= wanted);
            var scale = sizePt / font.FontUnitsPerEm * metrics.PixelsPerPoint;
            // A symmetric operator is centered on the math axis; one that is not sits on the baseline (MathML Core 3.2.4.3).
            var axis = MathOperators.PropertiesOf(token).Symmetric ? metrics.AxisHeight(sizePt) : double.NaN;

            // No variant is tall enough: the parts of the font's assembly, as many as the height asks for, are what a large operator is (MathML Core 3.2.4.3).
            if (variant == default && construction.Assembly is { } assembly
                && MathGlyphAssemblyShaper.Shape(assembly, mathTable.Variants.MinConnectorOverlap, wanted) is { } shaped)
            {
                var assembled = new StretchedGlyphResult(shaped.Parts, shaped.SizeDesignUnits, IsAssembly: true, shaped.Parts.Max(p => font.GetGlyphAdvanceWidthDesignUnits(p.GlyphId)));
                var half = assembled.SizeDesignUnits * scale / 2;
                if (double.IsNaN(axis)) axis = half;
                return new MathBox
                {
                    InlineSize = assembled.AdvanceWidthDesignUnits > 0 ? assembled.AdvanceWidthDesignUnits * scale : metrics.Graphics.MeasureString(GlyphText(token, metrics), font).Width,
                    Ascent = axis + half,
                    Descent = half - axis,
                    ItalicCorrection = assembly.ItalicsCorrection * scale,
                    Children = [],
                    PaintKind = MathPaintKind.Glyphs,
                    Font = font,
                    Glyphs = PositionStretchedGlyphs(assembled, half - axis, scale, font, axis),
                    PaintColor = token.PaintColor,
                };
            }

            if (variant == default)
                variant = construction.Variants.LastOrDefault(v => v.GlyphId != glyphId);
            if (variant == default)
                return null;
            var width = font.GetGlyphAdvanceWidthDesignUnits(variant.GlyphId);

            // The glyph's ink is what is centered on the axis, so it is drawn lower or higher than its own baseline by how far its center is from the axis.
            var ink = InkExtent(font, variant.GlyphId, scale);
            var halfGlyph = ink is { } extent ? (extent.Ascent + extent.Descent) / 2 : variant.AdvanceMeasurement * scale / 2;
            if (double.IsNaN(axis)) axis = halfGlyph;
            var drop = ink is { } e ? ((e.Ascent - e.Descent) / 2) - axis : 0;

            return new MathBox
            {
                InlineSize = width > 0 ? width * scale : metrics.Graphics.MeasureString(GlyphText(token, metrics), font).Width,
                Ascent = axis + halfGlyph,
                Descent = halfGlyph - axis,
                ItalicCorrection = mathTable.GlyphInfo.GetItalicsCorrection(variant.GlyphId) * scale,
                Children = [],
                PaintKind = MathPaintKind.Glyphs,
                Font = font,
                Glyphs = [new MathPositionedGlyph(variant.GlyphId, 0, drop)],
                PaintColor = token.PaintColor,
            };
        }

        /// <summary>Converts a <see cref="StretchedGlyphResult"/>'s parts into working-unit-space
        /// <see cref="MathPositionedGlyph"/>s within a box whose own bottom edge is at
        /// <paramref name="descent"/> (PeachPDF's Y-down convention). A single pre-sized variant is
        /// drawn like any ordinary glyph, at the box's own baseline (Y=0) - it's simply a bigger version
        /// of the same design, meant to be positioned the same way the unstretched glyph would be. An
        /// assembled shape has no such "natural" placement (its pieces are independent glyphs with no
        /// individually meaningful baseline), so its parts - shaped bottom-to-top, each carrying its own
        /// offset along the growth axis from the assembly's own bottom (OpenType MATH's "GlyphAssembly"
        /// part order, MathML Core §5.3.2) - are placed explicitly from the box's bottom upward.</summary>
        static IReadOnlyList<MathPositionedGlyph> PositionStretchedGlyphs(StretchedGlyphResult chosen, double descent, double scale, Font? font = null, double center = 0)
        {
            // With the font, the glyphs are painted where their ink is, not where their baselines put them: each part of an assembly stands, by the bottom of its ink,
            // at its offset from the bottom of the assembly (which is the bounding box of the shape), and a single glyph has the center of its ink at the center of the box.
            if (chosen.IsAssembly)
            {
                return chosen.Parts.Select(p =>
                {
                    var lift = font is not null && InkExtent(font, p.GlyphId, scale) is { } partInk ? partInk.Descent : 0;
                    return new MathPositionedGlyph(p.GlyphId, 0, descent - lift - p.OffsetDesignUnits * scale);
                }).ToArray();
            }

            var drop = font is not null && InkExtent(font, chosen.Parts[0].GlyphId, scale) is { } ink ? ((ink.Ascent - ink.Descent) / 2) - center : 0;
            return [new MathPositionedGlyph(chosen.Parts[0].GlyphId, 0, drop)];
        }

        /// <summary>The result of MathML Core's §5.3.2 "shape a stretchy glyph" algorithm for one glyph:
        /// either a single pre-sized <c>MathVariants</c> glyph (<see cref="IsAssembly"/> false, exactly
        /// one part at offset 0) or an assembled sequence of <c>GlyphAssembly</c> parts
        /// (<see cref="IsAssembly"/> true) - see <see cref="MathGlyphAssemblyShaper"/>.
        /// <see cref="AdvanceWidthDesignUnits"/> is these parts' own real <c>hmtx</c> horizontal advance
        /// (the largest, if more than one part) - the actual space the chosen/assembled glyph needs when
        /// drawn, as opposed to <see cref="SizeDesignUnits"/> (the vertical growth-direction extent
        /// <c>MathVariants</c> itself measures). Resolved once here, at selection time, so every caller
        /// of this method gets a structurally correct width instead of each re-deriving it.</summary>
        readonly record struct StretchedGlyphResult(
            IReadOnlyList<MathGlyphAssemblyShaper.ShapedPart> Parts, double SizeDesignUnits, bool IsAssembly,
            int AdvanceWidthDesignUnits);

        /// <summary>Finds or builds a vertical variant of <paramref name="glyphId"/> covering
        /// <paramref name="targetExtent"/> (working-unit-space height to match), per MathML Core
        /// §5.3.2's "shape a stretchy glyph" algorithm: the smallest pre-sized <c>MathVariants</c> entry
        /// that's already tall enough, else an assembled shape built from <c>GlyphAssembly</c> parts,
        /// else (nothing covers the target) the largest available pre-sized variant - matching the
        /// spec's own "if none of the stretch options above allowed to cover the target size, choose
        /// the last one that was tried" final fallback. Null when the font has no vertical construction
        /// data for this glyph at all.</summary>
        static StretchedGlyphResult? SelectVerticalVariant(
            MathTable mathTable, ushort glyphId, double targetExtent, double sizePt, MathMetrics metrics) =>
            SelectVariant(mathTable, glyphId, targetExtent, sizePt, metrics, horizontal: false);

        /// <summary>As <see cref="SelectVerticalVariant"/>, along either axis.</summary>
        static StretchedGlyphResult? SelectVariant(
            MathTable mathTable, ushort glyphId, double targetExtent, double sizePt, MathMetrics metrics, bool horizontal)
        {
            var construction = horizontal ? mathTable.Variants.GetHorizontalConstruction(glyphId) : mathTable.Variants.GetVerticalConstruction(glyphId);
            if (construction is null)
                return null;

            var referenceFont = metrics.ResolveFont(sizePt);
            var targetDesignUnits = targetExtent / sizePt * referenceFont.FontUnitsPerEm / metrics.PixelsPerPoint;

            int AdvanceWidthOf(IReadOnlyList<MathGlyphAssemblyShaper.ShapedPart> parts) =>
                parts.Max(p => referenceFont.GetGlyphAdvanceWidthDesignUnits(p.GlyphId));

            // The glyph itself is the first choice when it is big enough and the font does not list it among its variants.
            if (!horizontal && construction.Variants.All(v => v.GlyphId != glyphId) && InkExtent(referenceFont, glyphId, 1.0) is { } baseInk && baseInk.Ascent + baseInk.Descent is var baseSize && baseSize >= targetDesignUnits - 0.01)
            {
                MathGlyphAssemblyShaper.ShapedPart[] baseParts = [new(glyphId, 0)];
                return new StretchedGlyphResult(baseParts, (int)Math.Round(baseSize), IsAssembly: false, AdvanceWidthOf(baseParts));
            }

            var fit = construction.Variants.FirstOrDefault(v => v.AdvanceMeasurement >= targetDesignUnits);
            if (fit != default)
            {
                MathGlyphAssemblyShaper.ShapedPart[] fitParts = [new(fit.GlyphId, 0)];
                return new StretchedGlyphResult(fitParts, fit.AdvanceMeasurement, IsAssembly: false, AdvanceWidthOf(fitParts));
            }

            if (construction.Assembly is { } assembly &&
                MathGlyphAssemblyShaper.Shape(assembly, mathTable.Variants.MinConnectorOverlap, targetDesignUnits) is { } shaped)
            {
                return new StretchedGlyphResult(shaped.Parts, shaped.SizeDesignUnits, IsAssembly: true, AdvanceWidthOf(shaped.Parts));
            }

            if (construction.Variants.Count > 0)
            {
                var largest = construction.Variants[^1];
                MathGlyphAssemblyShaper.ShapedPart[] largestParts = [new(largest.GlyphId, 0)];
                return new StretchedGlyphResult(largestParts, largest.AdvanceMeasurement, IsAssembly: false, AdvanceWidthOf(largestParts));
            }

            return null;
        }

        // ---- mfrac -----------------------------------------------------------------------------------

        static MathBox LayoutFraction(MathFractionNode frac, MathMetrics metrics, StretchConstraint? constraint = null)
        {
            var numerator = LayoutNode(frac.Numerator, metrics, constraint);
            var denominator = LayoutNode(frac.Denominator, metrics);
            var sizePt = EffectiveSizePt(frac, metrics);

            var ruleThickness = frac.LineThickness is { } lt
                ? (lt.Unit == MathLengthUnit.Percent ? lt.Value / 100.0 * metrics.FractionRuleThickness(sizePt) : metrics.Length(lt, sizePt))
                : metrics.FractionRuleThickness(sizePt);
            var axis = metrics.AxisHeight(sizePt);
            var displayStyle = frac.DisplayStyle;

            var width = Math.Max(numerator.InlineSize, denominator.InlineSize);
            var numX = (width - numerator.InlineSize) / 2;
            var denX = (width - denominator.InlineSize) / 2;

            // MathML Core 3.3.2: how far each baseline sits from the fraction's own, up for the numerator and down for the denominator.
            double numeratorShift, denominatorShift;
            if (ruleThickness > 0)
            {
                // Each part is at least its constant away, and far enough that the gap between it and the bar is at least the minimum.
                numeratorShift = Math.Max(
                    metrics.FractionNumeratorShiftUp(sizePt, displayStyle),
                    axis + ruleThickness / 2 + metrics.FractionNumeratorGapMin(sizePt, displayStyle) + numerator.Descent);
                denominatorShift = Math.Max(
                    metrics.FractionDenominatorShiftDown(sizePt, displayStyle),
                    ruleThickness / 2 - axis + metrics.FractionDenominatorGapMin(sizePt, displayStyle) + denominator.Ascent);
            }
            else
            {
                // No bar: a stack, the parts moved apart until the gap between them is at least the minimum.
                numeratorShift = metrics.StackTopShiftUp(sizePt, displayStyle);
                denominatorShift = metrics.StackBottomShiftDown(sizePt, displayStyle);
                var gap = numeratorShift - numerator.Descent - (denominator.Ascent - denominatorShift);
                var shortfall = metrics.StackGapMin(sizePt, displayStyle) - gap;
                if (shortfall > 0)
                {
                    numeratorShift += shortfall / 2;
                    denominatorShift += shortfall / 2;
                }
            }

            var ascent = numeratorShift + numerator.Ascent;
            var descent = denominatorShift + denominator.Descent;

            var children = new List<MathPositionedBox>
            {
                new(numerator, numX, -(ascent - numerator.Ascent)),
                new(denominator, denX, descent - denominator.Descent),
            };

            return new MathBox
            {
                InlineSize = width,
                Ascent = ascent,
                Descent = descent,
                Children = children,
                PaintKind = ruleThickness > 0 ? MathPaintKind.Rule : MathPaintKind.None,
                RuleX = 0,
                RuleY = -axis - ruleThickness / 2,
                RuleWidth = width,
                RuleHeight = ruleThickness,
                PaintColor = frac.PaintColor,
            };
        }

        // ---- msqrt / mroot -----------------------------------------------------------------------------

        // What the font's rtlm feature makes of a character (OpenType: the right-to-left mirrored forms), or the glyph itself when it has none.
        static ushort RightToLeftForm(Font font, ushort glyphId, System.Text.Rune rune)
        {
            if (font.Typeface is not { } typeface)
                return glyphId;

            var run = PeachDrawing.Text.Shaping.Shaper.Shape(typeface, rune.ToString(), new PeachDrawing.Text.Shaping.ShapeSettings(
                ExplicitFeatures: [new PeachDrawing.Text.Shaping.FeatureSetting("rtlm", 1)], Kerning: false));
            return run.Glyphs.Count == 1 ? (ushort)run.Glyphs[0].GlyphIndex : glyphId;
        }

        static MathBox LayoutRadical(MathRadicalNode rad, MathMetrics metrics)
        {
            var radicand = LayoutNode(rad.Radicand, metrics);
            var sizePt = EffectiveSizePt(rad, metrics);
            var ruleThickness = metrics.RadicalRuleThickness(sizePt);
            var gap = metrics.RadicalVerticalGap(sizePt, rad.DisplayStyle);
            var extraAscender = metrics.RadicalExtraAscender(sizePt);

            // The radical sign (U+221A) is stretched to cover the radicand, the gap above it and the vinculum; a sign taller than that takes the excess out of the
            // gap, half of it (MathML Core 3.3.5). It is drawn with its top at the top of the vinculum, so how far it reaches below the baseline is its own size.
            var target = radicand.Ascent + radicand.Descent + gap + ruleThickness;
            var signWidth = sizePt * 0.75;
            var signFont = metrics.ResolveFont(sizePt);
            StretchedGlyphResult? signVariant = null;
            double signSize = 0, signInkAscent = 0, signScale = 0;
            if (signFont.MathTable is { } signMathTable && System.Text.Rune.TryCreate(0x221A, out var radicalRune))
            {
                var signGlyphId = (ushort)signFont.GetGlyphIndex(radicalRune);
                // Set right to left the radical sign is the font's mirrored form of it, which its rtlm feature substitutes.
                if (IsRightToLeft(rad, metrics))
                    signGlyphId = RightToLeftForm(signFont, signGlyphId, radicalRune);
                if (SelectVerticalVariant(signMathTable, signGlyphId, target, sizePt, metrics) is { } variant)
                {
                    signVariant = variant;
                    signScale = sizePt / signFont.FontUnitsPerEm * metrics.PixelsPerPoint;
                    if (variant.AdvanceWidthDesignUnits > 0)
                        signWidth = variant.AdvanceWidthDesignUnits * signScale;

                    // The ink of a single glyph says how tall it is and where its baseline falls; a built assembly is the size it was asked for.
                    if (!variant.IsAssembly && InkExtent(signFont, variant.Parts[0].GlyphId, signScale) is { } ink)
                    {
                        signSize = ink.Ascent + ink.Descent;
                        signInkAscent = ink.Ascent;
                    }
                    else
                    {
                        signSize = variant.SizeDesignUnits * signScale;
                        signInkAscent = signSize;
                    }
                }
            }

            if (signSize > target)
                gap += (signSize - target) / 2;

            var ascent = radicand.Ascent + gap + ruleThickness + extraAscender;
            var vinculumTop = ascent - extraAscender;
            var descent = Math.Max(radicand.Descent, signSize - vinculumTop);

            MathBox? signBox = null;
            if (signVariant is { } chosen)
            {
                signBox = new MathBox
                {
                    InlineSize = signWidth,
                    Ascent = ascent,
                    Descent = descent,
                    Children = [],
                    PaintKind = MathPaintKind.Glyphs,
                    Font = signFont,
                    Glyphs = chosen.IsAssembly
                        ? PositionStretchedGlyphs(chosen, signSize - vinculumTop, signScale)
                        : [new MathPositionedGlyph(chosen.Parts[0].GlyphId, 0, -vinculumTop + signInkAscent)],
                    PaintColor = rad.PaintColor,
                };
            }

            var width = signWidth + radicand.InlineSize;

            // Everything from here on (radicand + sign) shifts right by groupX to make room for the
            // index, when present (MathML 3 §3.3.4's kernBeforeDegree/kernAfterDegree).
            var indexWidth = 0.0;
            var groupX = signWidth;
            var children = new List<MathPositionedBox>();

            if (rad.Index is { } indexNode)
            {
                var index = LayoutNode(indexNode, metrics);
                var raise = ascent * metrics.RadicalDegreeBottomRaisePercent(sizePt) / 100.0;

                // MathML Core 3.3.5: the kern before the degree is never negative, and the one after it never takes back more than the degree is wide.
                var kernBefore = Math.Max(0, metrics.RadicalKernBeforeDegree(sizePt));
                var kernAfter = Math.Max(metrics.RadicalKernAfterDegree(sizePt), -index.InlineSize);
                indexWidth = index.InlineSize + kernBefore;
                groupX = indexWidth + signWidth + kernAfter;
                width += indexWidth + kernAfter;
                children.Add(new MathPositionedBox(index, kernBefore, -raise));
            }

            children.Add(new MathPositionedBox(radicand, groupX, 0));
            if (signBox is not null)
                children.Add(new MathPositionedBox(signBox, groupX - signWidth, 0));

            return new MathBox
            {
                InlineSize = width,
                Ascent = ascent,
                Descent = descent,
                Children = children,
                PaintKind = MathPaintKind.Rule,
                RuleX = groupX,
                RuleY = -vinculumTop,
                RuleWidth = radicand.InlineSize,
                RuleHeight = ruleThickness,
                PaintColor = rad.PaintColor,
            };
        }

        /// <summary>How far the ink of a token's text reaches above and below its baseline (the tallest and deepest glyph); null when none of its glyphs has an outline.</summary>
        static (double Ascent, double Descent)? TextInk(string text, Font font, double sizePt, MathMetrics metrics)
        {
            if (font.FontUnitsPerEm <= 0)
                return null;

            var scale = sizePt / font.FontUnitsPerEm * metrics.PixelsPerPoint;
            double ascent = double.MinValue, descent = double.MinValue;
            foreach (var rune in text.EnumerateRunes())
            {
                if (InkExtent(font, (ushort)font.GetGlyphIndex(rune), scale) is { } ink)
                {
                    ascent = Math.Max(ascent, ink.Ascent);
                    descent = Math.Max(descent, ink.Descent);
                }
            }

            // The ascent is taken up to a whole pixel, so the ink never starts above the box it is set in whichever way the text is snapped when it is drawn.
            return ascent == double.MinValue ? null : (Math.Ceiling(Math.Max(0, ascent)), Math.Max(0, descent));
        }

        /// <summary>How far one glyph's ink reaches above and below its baseline, in the units the font is scaled to by <paramref name="scale"/>; null when it has no outline.</summary>
        static (double Ascent, double Descent)? InkExtent(Font font, ushort glyphId, double scale)
        {
            if (font.Typeface is not { } typeface || !typeface.TryGetOutline(glyphId, out var outline) || outline.IsEmpty)
                return null;

            double min = double.MaxValue, max = double.MinValue;
            void Include(double y)
            {
                if (y < min) min = y;
                if (y > max) max = y;
            }

            foreach (var contour in outline.Contours)
            {
                Include(contour.Start.Y);
                foreach (var segment in contour.Segments)
                {
                    Include(segment.End.Y);
                    if (segment.IsCubic)
                    {
                        Include(segment.Control1.Y);
                        Include(segment.Control2.Y);
                    }
                }
            }

            return (max * scale, -min * scale);
        }

        // ---- msub / msup / msubsup ----------------------------------------------------------------

        static MathBox LayoutScript(MathScriptNode script, MathMetrics metrics, StretchConstraint? constraint = null)
        {
            var baseBox = LayoutNode(script.Base, metrics, constraint);
            var sizePt = EffectiveSizePt(script, metrics);

            var subBox = script.Sub is { } s ? LayoutNode(s, metrics) : null;
            var supBox = script.Sup is { } u ? LayoutNode(u, metrics) : null;

            // MathML Core 3.4.3: how far each script is shifted from the baseline (downward for the subscript, upward for the superscript), from the MATH parameters
            // and from how far the base and the script reach.
            var subShift = subBox is null ? 0 : Math.Max(
                Math.Max(metrics.SubscriptShiftDown(sizePt), baseBox.Descent + metrics.SubscriptBaselineDropMin(sizePt)),
                subBox.Ascent - metrics.SubscriptTopMax(sizePt));
            var supShift = supBox is null ? 0 : Math.Max(
                Math.Max(metrics.SuperscriptShiftUp(sizePt, script.Cramped), baseBox.Ascent - metrics.SuperscriptBaselineDropMax(sizePt)),
                supBox.Descent + metrics.SuperscriptBottomMin(sizePt));

            if (subBox is not null && supBox is not null)
            {
                // The gap between the bottom of the superscript and the top of the subscript: at least SubSuperscriptGapMin, found by lowering the subscript, then raising
                // the superscript up to SuperscriptBottomMaxWithSubscript (and lowering the subscript back by as much).
                var gap = (supShift - supBox.Descent) - (subBox.Ascent - subShift);
                var minimum = metrics.SubSuperscriptGapMin(sizePt);
                if (gap < minimum)
                {
                    subShift += minimum - gap;
                    var adjustment = metrics.SuperscriptBottomMaxWithSubscript(sizePt) - (supShift - supBox.Descent);
                    if (adjustment > 0)
                    {
                        supShift += adjustment;
                        subShift -= adjustment;
                    }
                }
            }

            var children = new List<MathPositionedBox> { new(baseBox, 0, 0) };
            var x = baseBox.InlineSize;
            var scriptsWidth = 0.0;

            // The superscript starts right at the base's advance; the subscript is brought back by the base's italic correction, which is how far the two are apart.
            if (supBox is not null)
            {
                children.Add(new MathPositionedBox(supBox, x, -supShift));
                scriptsWidth = Math.Max(scriptsWidth, supBox.InlineSize);
            }
            if (subBox is not null)
            {
                children.Add(new MathPositionedBox(subBox, x - baseBox.ItalicCorrection, subShift));
                scriptsWidth = Math.Max(scriptsWidth, subBox.InlineSize - baseBox.ItalicCorrection);
            }

            var ascent = Math.Max(baseBox.Ascent, supBox is null ? 0 : supBox.Ascent + supShift);
            var descent = Math.Max(baseBox.Descent, subBox is null ? 0 : subBox.Descent + subShift);

            return new MathBox
            {
                InlineSize = x + scriptsWidth + metrics.SpaceAfterScript(sizePt),
                Ascent = ascent,
                Descent = descent,
                Children = children,
                PaintColor = script.PaintColor,
            };
        }

        // ---- munder / mover / munderover -----------------------------------------------------------

        static MathBox LayoutUnderOver(MathUnderOverNode uo, MathMetrics metrics, StretchConstraint? constraint = null)
        {
            // MathML Core 3.4.2: outside display style the limits of an operator that has movablelimits are set as scripts.
            if (!uo.DisplayStyle && MathOperators.CoreOperator(uo.Base) is { } core && MathOperators.PropertiesOf(core).MovableLimits)
            {
                return LayoutScript(new MathScriptNode
                {
                    DisplayStyle = uo.DisplayStyle,
                    ScriptLevel = uo.ScriptLevel,
                    PaintColor = uo.PaintColor,
                    FontSizePt = uo.FontSizePt,
                    Base = uo.Base,
                    Sub = uo.Under,
                    Sup = uo.Over,
                }, metrics, constraint);
            }

            var sizePt = EffectiveSizePt(uo, metrics);

            // MathML Core 3.4.2.2: the children that are embellished operators stretching along the inline axis cover the widest of the others (or nothing, when
            // there are no others); the others are laid out first.
            var stretchesInline = new[] { uo.Base, uo.Under, uo.Over }.Select(c => c is not null && StretchesAlongTheInlineAxis(c)).ToArray();
            var widest = 0.0;
            MathBox? firstBase = null, firstUnder = null, firstOver = null;
            if (!stretchesInline[0]) { firstBase = LayoutNode(uo.Base, metrics, constraint); widest = Math.Max(widest, firstBase.InlineSize); }
            if (uo.Under is { } plainUnder && !stretchesInline[1]) { firstUnder = LayoutNode(plainUnder, metrics); widest = Math.Max(widest, firstUnder.InlineSize); }
            if (uo.Over is { } plainOver && !stretchesInline[2]) { firstOver = LayoutNode(plainOver, metrics); widest = Math.Max(widest, firstOver.InlineSize); }

            // An embellished operator asked to cover a width by the element around it passes that on to the one it embellishes.
            if (constraint is { Inline: { } covered }) widest = Math.Max(widest, covered);

            var inlineAsked = new StretchConstraint(0, 0, widest);
            var baseBox = firstBase ?? LayoutNode(uo.Base, metrics, inlineAsked);

            var children = new List<MathPositionedBox> { new(baseBox, 0, 0) };
            var width = baseBox.InlineSize;
            var ascent = baseBox.Ascent;
            var descent = baseBox.Descent;

            // MathML Core 3.4.2: which parameters place a limit depends on the base, an embellished large operator, an embellished stretchy
            // operator along the inline axis, or any other.
            var baseCore = MathOperators.CoreOperator(uo.Base);
            var props = baseCore is null ? default(OperatorProperties?) : MathOperators.PropertiesOf(baseCore);
            var isLargeOp = props is { LargeOp: true };
            var isStretchStack = props is { Stretchy: true, InlineAxis: true };
            var accentOver = uo.AccentOverride == true;
            var accentUnder = uo.AccentUnderOverride == true;

            double overShift = 0, overExtraAscender = 0, underShift = 0, underExtraDescender = 0;
            MathBox? overBox = null, underBox = null;

            if (uo.Over is { } overNode)
            {
                overBox = firstOver ?? LayoutNode(overNode, metrics, inlineAsked);
                if (isLargeOp)
                    overShift = Math.Max(metrics.UpperLimitBaselineRiseMin(sizePt), metrics.UpperLimitGapMin(sizePt) + overBox.Descent);
                else if (isStretchStack)
                    overShift = Math.Max(metrics.StretchStackTopShiftUp(sizePt), metrics.StretchStackGapAboveMin(sizePt) + overBox.Descent);
                else
                {
                    overShift = (!accentOver ? metrics.OverbarVerticalGap(sizePt)
                        : Math.Max(0, metrics.AccentBaseHeight(sizePt) - baseBox.Ascent)) + overBox.Descent;
                    overExtraAscender = metrics.OverbarExtraAscender(sizePt);
                }

                children.Add(new MathPositionedBox(overBox, 0, -(baseBox.Ascent + overShift)));
                width = Math.Max(width, overBox.InlineSize);
                ascent = Math.Max(baseBox.Ascent, overBox.Ascent + baseBox.Ascent + overShift + overExtraAscender);
                descent = Math.Max(descent, overBox.Descent - overShift);
            }

            if (uo.Under is { } underNode)
            {
                underBox = firstUnder ?? LayoutNode(underNode, metrics, inlineAsked);
                if (isLargeOp)
                    underShift = Math.Max(metrics.LowerLimitBaselineDropMin(sizePt), metrics.LowerLimitGapMin(sizePt) + underBox.Ascent);
                else if (isStretchStack)
                    underShift = Math.Max(metrics.StretchStackBottomShiftDown(sizePt), metrics.StretchStackGapBelowMin(sizePt) + underBox.Ascent);
                else
                {
                    underShift = (accentUnder ? 0 : metrics.UnderbarVerticalGap(sizePt)) + underBox.Ascent;
                    underExtraDescender = metrics.UnderbarExtraDescender(sizePt);
                }

                children.Add(new MathPositionedBox(underBox, 0, baseBox.Descent + underShift));
                width = Math.Max(width, underBox.InlineSize);
                descent = Math.Max(descent, underBox.Descent + baseBox.Descent + underShift + underExtraDescender);
                ascent = Math.Max(ascent, underBox.Ascent - baseBox.Descent - underShift);
            }

            // Everything is centered on the widest of them.
            for (int i = 0; i < children.Count; i++)
            {
                var c = children[i];
                children[i] = c with { X = (width - c.Box.InlineSize) / 2 };
            }

            return new MathBox { InlineSize = width, Ascent = ascent, Descent = descent, Children = children, PaintColor = uo.PaintColor };
        }

        // ---- mmultiscripts -----------------------------------------------------------------------------

        static MathBox LayoutMultiscripts(MathMultiscriptsNode ms, MathMetrics metrics, StretchConstraint? constraint = null)
        {
            var baseBox = LayoutNode(ms.Base, metrics, constraint);
            var sizePt = EffectiveSizePt(ms, metrics);

            // Every script is laid out first: they share one shift for the subscripts and one for the superscripts (MathML Core 3.4.7, as 3.4.3 for one pair).
            (MathBox? Sub, MathBox? Sup) Lay(MathScriptPair pair) =>
                (pair.Sub is { } sub ? LayoutNode(sub, metrics) : null, pair.Sup is { } sup ? LayoutNode(sup, metrics) : null);

            var post = ms.PostScripts.Select(Lay).ToList();
            var pre = ms.PreScripts.Select(Lay).ToList();
            var all = post.Concat(pre).ToList();

            var subShift = metrics.SubscriptShiftDown(sizePt);
            var supShift = metrics.SuperscriptShiftUp(sizePt, ms.Cramped);
            foreach (var (sub, sup) in all)
            {
                if (sub is not null)
                    subShift = Math.Max(subShift, Math.Max(baseBox.Descent + metrics.SubscriptBaselineDropMin(sizePt), sub.Ascent - metrics.SubscriptTopMax(sizePt)));
                if (sup is not null)
                    supShift = Math.Max(supShift, Math.Max(baseBox.Ascent - metrics.SuperscriptBaselineDropMax(sizePt), sup.Descent + metrics.SuperscriptBottomMin(sizePt)));
            }

            foreach (var (sub, sup) in all)
            {
                if (sub is null || sup is null)
                    continue;

                var gap = (supShift - sup.Descent) - (sub.Ascent - subShift);
                var minimum = metrics.SubSuperscriptGapMin(sizePt);
                if (gap < minimum)
                {
                    subShift += minimum - gap;
                    var adjustment = metrics.SuperscriptBottomMaxWithSubscript(sizePt) - (supShift - sup.Descent);
                    if (adjustment > 0)
                    {
                        supShift += adjustment;
                        subShift -= adjustment;
                    }
                }
            }

            var children = new List<MathPositionedBox>();
            double x = 0;
            double ascent = baseBox.Ascent, descent = baseBox.Descent;
            var space = metrics.SpaceAfterScript(sizePt);

            // The scripts before the base are set against it, at the end of their column, as the ones after it are set at the start of theirs.
            void Place((MathBox? Sub, MathBox? Sup) pair, double italicCorrection, bool againstTheEnd = false)
            {
                var pairWidth = Math.Max(pair.Sub?.InlineSize ?? 0, pair.Sup is { } width ? italicCorrection + width.InlineSize : 0);
                if (pair.Sub is { } sub)
                {
                    children.Add(new MathPositionedBox(sub, againstTheEnd ? x + pairWidth - sub.InlineSize : x, subShift));
                    descent = Math.Max(descent, sub.Descent + subShift);
                }

                if (pair.Sup is { } sup)
                {
                    children.Add(new MathPositionedBox(sup, againstTheEnd ? x + pairWidth - sup.InlineSize : x + italicCorrection, -supShift));
                    ascent = Math.Max(ascent, sup.Ascent + supShift);
                }

                x += pairWidth + space;
            }

            foreach (var pair in pre)
                Place(pair, 0, againstTheEnd: true);

            children.Add(new MathPositionedBox(baseBox, x, 0));

            // The mprescripts element is a box of its own at the start of the base, centered on it.
            if (ms.PrescriptsMarker is { } marker)
            {
                var markerBox = LayoutNode(marker, metrics);
                // Its border box is what is centered: a margin of its own does not move it.
                var (markerMarginTop, _, markerMarginBottom, _) = markerBox.Margin ?? default;
                var markerCenter = ((markerBox.Ascent - markerMarginTop) - (markerBox.Descent - markerMarginBottom)) / 2;
                children.Add(new MathPositionedBox(markerBox, x, markerCenter - (baseBox.Ascent - baseBox.Descent) / 2));
            }

            x += baseBox.InlineSize;

            // The italic correction of the base moves the first superscript after it, and only that one.
            for (int i = 0; i < post.Count; i++)
                Place(post[i], i == 0 ? baseBox.ItalicCorrection : 0);

            return new MathBox { InlineSize = x, Ascent = ascent, Descent = descent, Children = children, PaintColor = ms.PaintColor };
        }

        // ---- mtable ------------------------------------------------------------------------------------

        static MathBox LayoutTable(MathTableNode table, MathMetrics metrics)
        {
            var sizePt = EffectiveSizePt(table, metrics);
            // MathML Core has no spacing between the cells of a table: what holds them apart is their own padding.
            const double rowSpacing = 0, colSpacing = 0;
            var rowCount = table.Rows.Count;

            // The cells are placed in a grid, as in an HTML table: each takes the next free column of its row, and the rows and columns it spans are taken from the
            // rows below and the columns beside it.
            var placed = new List<(int Row, int Col, int RowSpan, int ColSpan, MathBox Box)>();
            var occupied = new HashSet<int>[rowCount];
            for (var r = 0; r < rowCount; r++)
                occupied[r] = [];

            var columnCount = 0;
            for (var r = 0; r < rowCount; r++)
            {
                var col = 0;
                foreach (var cell in table.Rows[r].Cells)
                {
                    while (occupied[r].Contains(col)) col++;
                    var colSpan = Math.Max(1, cell.ColumnSpan);
                    var rowSpan = cell.RowSpan == 0 ? rowCount - r : Math.Min(cell.RowSpan, rowCount - r);
                    for (var rr = r; rr < r + rowSpan; rr++)
                        for (var cc = col; cc < col + colSpan; cc++)
                            occupied[rr].Add(cc);

                    placed.Add((r, col, rowSpan, colSpan, LayoutNode(cell, metrics)));
                    col += colSpan;
                    columnCount = Math.Max(columnCount, col);
                }
            }

            // Column widths: the cells of one column first, then the wider ones that span several share out what they need beyond what the columns have.
            var columnWidths = new double[columnCount];
            foreach (var p in placed.Where(p => p.ColSpan == 1))
                columnWidths[p.Col] = Math.Max(columnWidths[p.Col], p.Box.InlineSize);
            foreach (var p in placed.Where(p => p.ColSpan > 1).OrderBy(p => p.ColSpan))
            {
                var have = Enumerable.Range(p.Col, p.ColSpan).Sum(c => columnWidths[c]) + (p.ColSpan - 1) * colSpacing;
                if (p.Box.InlineSize > have)
                    for (var c = p.Col; c < p.Col + p.ColSpan; c++)
                        columnWidths[c] += (p.Box.InlineSize - have) / p.ColSpan;
            }

            // Row heights likewise: a row is as tall above and below its baseline as the cells that sit on it.
            var rowAscent = new double[rowCount];
            var rowDescent = new double[rowCount];
            foreach (var p in placed.Where(p => p.RowSpan == 1))
            {
                rowAscent[p.Row] = Math.Max(rowAscent[p.Row], p.Box.Ascent);
                rowDescent[p.Row] = Math.Max(rowDescent[p.Row], p.Box.Descent);
            }
            foreach (var p in placed.Where(p => p.RowSpan > 1).OrderBy(p => p.RowSpan))
            {
                var have = Enumerable.Range(p.Row, p.RowSpan).Sum(r => rowAscent[r] + rowDescent[r]) + (p.RowSpan - 1) * rowSpacing;
                var need = p.Box.Ascent + p.Box.Descent;
                if (need > have)
                    rowDescent[p.Row + p.RowSpan - 1] += need - have;
            }

            var rightToLeft = IsRightToLeft(table, metrics);
            var totalWidth = columnWidths.Sum() + Math.Max(0, columnCount - 1) * colSpacing;
            var columnX = new double[columnCount];
            for (var c = 1; c < columnCount; c++)
                columnX[c] = columnX[c - 1] + columnWidths[c - 1] + colSpacing;

            var totalHeight = Enumerable.Range(0, rowCount).Sum(r => rowAscent[r] + rowDescent[r]) + Math.Max(0, rowCount - 1) * rowSpacing;
            var rowTop = new double[rowCount];
            var y = -totalHeight / 2;
            for (var r = 0; r < rowCount; r++)
            {
                rowTop[r] = y;
                y += rowAscent[r] + rowDescent[r] + rowSpacing;
            }

            var children = new List<MathPositionedBox>();
            for (var r = 0; r < rowCount; r++)
            {
                var baseline = rowTop[r] + rowAscent[r];
                var cells = new List<MathPositionedBox>();
                foreach (var p in placed.Where(p => p.Row == r))
                {
                    var spanWidth = Enumerable.Range(p.Col, p.ColSpan).Sum(c => columnWidths[c]) + (p.ColSpan - 1) * colSpacing;
                    var cellX = columnX[p.Col] + (spanWidth - p.Box.InlineSize) / 2; // centered - see accepted gap for columnalign
                    var cellY = 0.0;
                    if (p.RowSpan > 1)
                    {
                        // A cell over several rows sits in the middle of them.
                        var last = p.Row + p.RowSpan - 1;
                        var spanHeight = rowTop[last] + rowAscent[last] + rowDescent[last] - rowTop[p.Row];
                        cellY = rowTop[p.Row] + (spanHeight - p.Box.Ascent - p.Box.Descent) / 2 + p.Box.Ascent - baseline;
                    }

                    // The cells of a right-to-left table run from the right: each takes the place its mirror image had.
                    cells.Add(new MathPositionedBox(p.Box, rightToLeft ? totalWidth - cellX - p.Box.InlineSize : cellX, cellY));
                }

                // The row is a box of its own, as wide as the table and as tall as its cells, so the mtr element has a rectangle.
                children.Add(new MathPositionedBox(new MathBox
                {
                    InlineSize = totalWidth,
                    Ascent = rowAscent[r],
                    Descent = rowDescent[r],
                    Children = cells,
                    PaintColor = table.Rows[r].PaintColor,
                    Node = table.Rows[r],
                }, 0, baseline));
            }

            var axis = metrics.AxisHeight(sizePt);
            var totalAscent = totalHeight / 2 + axis;
            var totalDescent = totalHeight / 2 - axis;

            return new MathBox
            {
                InlineSize = totalWidth,
                Ascent = Math.Max(0, totalAscent),
                Descent = totalDescent,
                Children = children,
                PaintColor = table.PaintColor,
            };
        }

        // ---- mspace / mphantom -----------------------------------------------------------------------

        /// <summary>A length on the grid of a 64th of a CSS pixel that browsers lay out on, so that 5/18 em and 0.27777em, which differ by less than anything visible, are the same length.</summary>
        static double OnLayoutGrid(double value, MathMetrics metrics)
        {
            var grid = 0.75 * metrics.PixelsPerPoint / 64;
            return Math.Round(value / grid) * grid;
        }

        static MathBox LayoutSpace(MathSpaceNode space, MathMetrics metrics)
        {
            var sizePt = EffectiveSizePt(space, metrics);
            return new MathBox
            {
                InlineSize = OnLayoutGrid(metrics.Length(space.Width, sizePt, space.LineHeight), metrics),
                Ascent = metrics.Length(space.Height, sizePt, space.LineHeight),
                Descent = metrics.Length(space.Depth, sizePt, space.LineHeight),
                Children = [],
                PaintColor = space.PaintColor,
            };
        }

        static MathBox LayoutPhantom(MathPhantomNode phantom, MathMetrics metrics, StretchConstraint? constraint = null)
        {
            var content = LayoutNode(phantom.Content, metrics, constraint);
            // The size of the content, which is laid out as it is (its elements have their places) but never painted: mphantom's "reserve the space, draw
            // nothing".
            return new MathBox
            {
                InlineSize = content.InlineSize,
                Ascent = content.Ascent,
                Descent = content.Descent,
                Children = [new MathPositionedBox(content, 0, 0)],
                PaintColor = phantom.PaintColor,
                Invisible = true,
            };
        }

        // ---- mpadded -----------------------------------------------------------------------------------

        /// <summary>MathML Core §3.3.6's "requested parameters" - a <c>width</c>/<c>height</c>/<c>depth</c>/
        /// <c>lspace</c>/<c>voffset</c> attribute resolves to <paramref name="fallback"/> when it's absent,
        /// unparseable, or (per spec) a percentage - <c>mpadded</c>'s attributes are plain CSS
        /// <c>&lt;length-percentage&gt;</c>s, not MathML's own relative "+2pt"/"150%" adjustment grammar,
        /// and a percentage value is explicitly excluded from every one of the five "resolved value"
        /// branches (falling through to that attribute's own default instead of being resolved against
        /// anything).</summary>
        static double ResolvedPaddedLength(string? raw, double fallback, double sizePt, MathMetrics metrics)
        {
            if (MathAttributeParser.TryParseLength(raw) is not { Unit: not MathLengthUnit.Percent } length)
                return fallback;
            return metrics.Length(length, sizePt);
        }

        static MathBox LayoutPadded(MathPaddedNode padded, MathMetrics metrics, StretchConstraint? constraint = null)
        {
            var inner = LayoutNode(padded.Content, metrics, constraint);
            var sizePt = EffectiveSizePt(padded, metrics);

            var width = ResolvedPaddedLength(padded.Width, inner.InlineSize, sizePt, metrics);
            // MathML Core 3.3.6: height and depth default to the content's own ascent and descent.
            var height = Math.Max(0, ResolvedPaddedLength(padded.Height, inner.Ascent, sizePt, metrics));
            var depth = Math.Max(0, ResolvedPaddedLength(padded.Depth, inner.Descent, sizePt, metrics));
            var lspace = Math.Max(0, ResolvedPaddedLength(padded.LSpace, 0, sizePt, metrics));
            // voffset is deliberately not clamped - a negative value is valid and shifts content down.
            var voffset = ResolvedPaddedLength(padded.VOffset, 0, sizePt, metrics);

            return new MathBox
            {
                InlineSize = width,
                Ascent = height,
                Descent = depth,
                // The inner box's own alphabetic baseline shifts away from this box's baseline, towards
                // line-over (up), by voffset - PeachPDF's Y-down convention negates that.
                Children = [new MathPositionedBox(inner, lspace, -voffset)],
                PaintColor = padded.PaintColor,
            };
        }
    }
}
