#region PeachPDF - A .NET library for rendering HTML to PDF
//
// Builds a MathNode presentation tree from an IMathSourceNode - the MathML equivalent of
// SvgTreeBuilder. A single recursive pass (unlike SvgTreeBuilder's two-pass id-collection + build:
// MathML has no forward-reference id system like SVG's url(#id), so nothing needs pre-registering).
//
// Presentation-markup element set: MathML Core's (mi/mn/mo/mtext/ms, mrow, mfrac, msqrt/mroot,
// mstyle, mspace, mphantom, mpadded, merror, msub/msup/msubsup, munder/mover/munderover,
// mmultiscripts, mtable/mtr/mlabeledtr/mtd, menclose), plus best-effort handling of the MathML-3-only
// elements it dropped: maction renders only its first child, discarding the
// rest (no interactivity - PDF has no notion of it here); mfenced is an unknown element and
// renders as a plain row of its children, as in every engine that still ships MathML; <semantics> renders only its first
// (presentation-markup) child, <annotation>/<annotation-xml> are recorded but never laid out/painted.
// Elementary math (mstack/mlongdiv) is out of scope entirely - see the accepted-gap note filed for it.
//
#endregion

using System;
using System.Collections.Generic;
using System.Linq;
using PeachDrawing.Core;

namespace PeachBrackets.MathML
{
    internal static class MathTreeBuilder
    {
        /// <summary>Builds a <see cref="MathDocument"/> from the root <c>&lt;math&gt;</c> source node.</summary>
        public static MathDocument Build(IMathSourceNode mathRoot, RenderContext renderContext)
        {
            var display = string.Equals(mathRoot.GetAttribute("display")?.Trim(), "block", StringComparison.OrdinalIgnoreCase) ? "block" : "inline";

            // MathML Core §2.1: display="block" (or the legacy MathML 3 mode="display") starts
            // displaystyle true; inline starts it false.
            var context = new MathBuildContext(
                DisplayStyle: display == "block",
                ScriptLevel: 0,
                FontSizePt: mathRoot.FontSizePt,
                RenderContext: renderContext)
            {
                FontResolver = mathRoot.GetFontAtSize,
            };

            context = ApplyStyleAttributes(mathRoot, context);

            // <math>'s own children follow the same "implicit row only if more than one" rule as
            // mtd/mstyle/mphantom (BuildRowOrSingle) - NOT mrow's own "always a row, even with one
            // child" rule. A single <semantics> child (by far the most common shape MathJax/Pandoc/
            // LaTeXML output produces) is then unwrapped to its first, presentation-markup child by
            // BuildNode's own "semantics" case below - there is no separate root-level special case for
            // it, since <math><semantics>...</semantics></math> is structurally no different from
            // <math><mrow>...</mrow></math> as far as this dispatch is concerned.
            var root = BuildRowOrSingle([.. mathRoot.Children], context);
            MathOperators.AssignParents(root);

            return new MathDocument
            {
                Root = root,
                Display = display,
                ResolveFont = mathRoot.GetFontAtSize,
                ResolveFallbackFont = mathRoot.GetFontForCodepoint,
                Viewport = mathRoot.ViewportSize,
                RightToLeft = string.Equals(mathRoot.GetAttribute("dir")?.Trim(), "rtl", StringComparison.OrdinalIgnoreCase),
            };
        }

        /// <summary>Applies <c>displaystyle</c>/<c>scriptlevel</c>/<c>mathsize</c> overrides carried by
        /// <paramref name="node"/> itself - used both for <c>&lt;math&gt;</c>'s own attributes and for
        /// <c>&lt;mstyle&gt;</c>'s (MathML 3 §3.3.4). <c>mathcolor</c> is deliberately not folded into
        /// the threaded context here - see <see cref="MathNode.PaintColor"/>'s own doc comment for why it's
        /// resolved per-node instead.</summary>
        static MathBuildContext ApplyStyleAttributes(IMathSourceNode node, MathBuildContext context)
        {
            var displayStyle = MathAttributeParser.ParseDisplayStyle(node.GetAttribute("displaystyle"), context.DisplayStyle);
            var scriptLevel = MathAttributeParser.ParseScriptLevel(node.GetAttribute("scriptlevel"), context.ScriptLevel);

            // An element that is a box has its font size from CSS (its own rule, or the mathsize the cascade has mapped); a source element has no style of its
            // own, so mathsize is all there is.
            var fontSizePt = node.Box is not null
                ? node.FontSizePt
                : MathAttributeParser.ParseMathSize(node.GetAttribute("mathsize"), context.FontSizePt);

            return ApplyCssStyle(node, context with { DisplayStyle = displayStyle, ScriptLevel = scriptLevel, FontSizePt = fontSizePt });
        }

        /// <summary>Applies an author's <c>math-style</c>/<c>math-depth</c> on <paramref name="node"/>, which win over the <c>displaystyle</c>/<c>scriptlevel</c>
        /// attributes: those are presentational hints for the properties (MathML Core section 3.3).</summary>
        static MathBuildContext ApplyCssStyle(IMathSourceNode node, MathBuildContext context) =>
            context with
            {
                DisplayStyle = node.CssDisplayStyle ?? context.DisplayStyle,
                ScriptLevel = MathAttributeParser.ParseMathDepth(node.CssMathDepth, context.ScriptLevel),
            };

        /// <summary>This node's own effective color: its <c>mathcolor</c> attribute if present,
        /// otherwise its already-CSS-cascaded <see cref="IMathSourceNode.PaintColor"/>.</summary>
        static PaintColor ResolveColor(IMathSourceNode node, MathBuildContext context) =>
            MathAttributeParser.TryParseColor(node.GetAttribute("mathcolor"), context.RenderContext) ?? node.PaintColor;

        /// <summary>Builds one child list as a single node (no wrapping) when it has exactly one entry,
        /// or an inferred <see cref="MathRowNode"/> otherwise (MathML Core's implicit-mrow rule for a
        /// schema whose grammar names a single "argument" position).</summary>
        static MathNode BuildRowOrSingle(IReadOnlyList<IMathSourceNode> children, MathBuildContext context)
        {
            if (children.Count == 1)
                return BuildNode(children[0], context);

            return new MathRowNode
            {
                DisplayStyle = context.DisplayStyle,
                ScriptLevel = context.ScriptLevel,
                PaintColor = children.Count > 0 ? ResolveColor(children[0], context) : PaintColor.Empty,
                FontSizePt = context.FontSizePt,
                Children = [.. children.Select(c => BuildNode(c, context))],
            };
        }

        static MathNode BuildNode(IMathSourceNode node, MathBuildContext context)
        {
            // mstyle applies the same through its attributes in BuildStyle; any other element only has the CSS properties.
            if (node.Name != "mstyle") context = ApplyStyleAttributes(node, context);

            // math-shift: compact asks for the cramped style, which what is inside inherits.
            if (node.Box?.MathShift is { IsGlobalValue: false, IsUnresolved: false } shift && shift.Value == PeachBrackets.Css.MathShiftMode.Compact)
                context = context with { Cramped = true };

            // An element with a font face of its own sets itself and what it holds in it (MathML Core: each element's own font, and so its MATH constants).
            Func<double, Font>? ownFont = null;
            if (node.Box is not null && context.FontResolver is { } enclosing)
            {
                var probe = Math.Max(context.FontSizePt, 1);
                var mine = node.GetFontAtSize(probe).Typeface;
                if (mine is not null && !ReferenceEquals(mine, enclosing(probe).Typeface))
                {
                    ownFont = node.GetFontAtSize;
                    context = context with { FontResolver = ownFont };
                }
            }

            // MathML Core 3.3: an element with the wrong number of children (a fraction of one, a root of three...) lays out as an mrow of them.
            var invalid = node.Name switch
            {
                "mfrac" or "mroot" or "msub" or "msup" or "munder" or "mover" => node.Children.Count() != 2,
                "msubsup" or "munderover" => node.Children.Count() != 3,
                "mmultiscripts" => !IsValidMultiscripts(node),
                _ => false,
            };

            // An element whose content was laid out as boxes of its own (an annotation with a display) is one box of the formula, as a token with HTML in it is.
            var built = node.HtmlContentSize is not null && node.Name is not ("mi" or "mo" or "mn" or "mtext" or "ms") ? BuildIsland(node, context)
                : invalid ? BuildRow(node, context, node.Name is "mfrac" or "msub" or "msup" or "msubsup" or "munder" or "mover" or "munderover" or "mmultiscripts") : node.Name switch
            {
                "mrow" => BuildRow(node, context),
                "mi" => BuildToken(node, context, MathTokenKind.Identifier),
                "mn" => BuildToken(node, context, MathTokenKind.Number),
                "mo" => BuildOperatorToken(node, context),
                "mtext" => BuildToken(node, context, MathTokenKind.Text),
                "ms" => BuildToken(node, context, MathTokenKind.StringLiteral),
                "mstyle" => BuildStyle(node, context),
                "mfrac" => BuildFraction(node, context),
                "msqrt" => BuildRadical(node, context, hasIndex: false),
                "mroot" => BuildRadical(node, context, hasIndex: true),
                "msub" => BuildScript(node, context, hasSub: true, hasSup: false),
                "msup" => BuildScript(node, context, hasSub: false, hasSup: true),
                "msubsup" => BuildScript(node, context, hasSub: true, hasSup: true),
                "munder" => BuildUnderOver(node, context, hasUnder: true, hasOver: false),
                "mover" => BuildUnderOver(node, context, hasUnder: false, hasOver: true),
                "munderover" => BuildUnderOver(node, context, hasUnder: true, hasOver: true),
                "mmultiscripts" => BuildMultiscripts(node, context),
                "mtable" => BuildTable(node, context),
                "mspace" => BuildSpace(node, context),
                "mphantom" => BuildPhantom(node, context),
                "mpadded" => BuildPadded(node, context),
                "menclose" => BuildEnclose(node, context),
                "merror" => BuildError(node, context),
                "maction" => BuildAction(node, context),
                // The children that are displayed: all but the first are not, until an author's display says otherwise (MathML Core 3.8; the user agent's rule is in CssDefaults).
                "semantics" => BuildRowOrSingle(DisplayedChildren(node), context),
                _ => BuildRow(node, context), // unknown element: degrade to an anonymous row of its children
            };

            built.Cramped = context.Cramped;
            built.ExplicitFontSize |= node.FontSizeDeclared;

            // The innermost node keeps the element when one node stands for several (a single-child row is its child).
            if (ownFont is not null)
            {
                built.FontResolver ??= ownFont;
                built.FallbackResolver ??= node.GetFontForCodepoint;
            }

            if (node.Box is { } origin)
            {
                if (built.Origin is null)
                    built.Origin = origin;
                else if (!ReferenceEquals(built.Origin, origin))
                {
                    // An element that is only what it holds (maction, semantics, a lone mstyle) has the box its content has - until it has a box of its own to ask for.
                    if (HasBoxOfItsOwn(origin))
                    {
                        return new MathRowNode
                        {
                            DisplayStyle = built.DisplayStyle,
                            ScriptLevel = built.ScriptLevel,
                            PaintColor = built.PaintColor,
                            FontSizePt = built.FontSizePt,
                            Children = [built],
                            Origin = origin,
                        };
                    }

                    (built.SharedOrigins ??= []).Add(origin);
                }
            }
            return built;
        }

        static bool IsSet(string? length) => !string.IsNullOrEmpty(length) && !length.Equals("auto", StringComparison.OrdinalIgnoreCase) && !length.Equals("none", StringComparison.OrdinalIgnoreCase);

        // Whether the element asks for a box beyond its content's: a margin, border or padding, a size, or size containment.
        static bool HasBoxOfItsOwn(PeachBrackets.Html.Dom.CssBox element) =>
            element.ActualMarginTop != 0 || element.ActualMarginRight != 0 || element.ActualMarginBottom != 0 || element.ActualMarginLeft != 0
            || element.ActualBorderTopWidth != 0 || element.ActualBorderRightWidth != 0 || element.ActualBorderBottomWidth != 0 || element.ActualBorderLeftWidth != 0
            || element.ActualPaddingTop != 0 || element.ActualPaddingRight != 0 || element.ActualPaddingBottom != 0 || element.ActualPaddingLeft != 0
            || IsSet(element.Width) || IsSet(element.Height)
            || IsSet(element.MinWidth) || IsSet(element.MinHeight)
            || IsSet(element.MaxWidth) || IsSet(element.MaxHeight)
            || element.AppliesSizeContainment;

        static MathNode BuildRow(IMathSourceNode node, MathBuildContext context, bool embellishedByFirstChild = false) => new MathRowNode
        {
            EmbellishedByFirstChild = embellishedByFirstChild,
            DisplayStyle = context.DisplayStyle,
            ScriptLevel = context.ScriptLevel,
            PaintColor = ResolveColor(node, context),
            FontSizePt = context.FontSizePt,
            Children = [.. node.Children.Select(c => BuildNode(c, context))],
        };

        /// <summary>An element whose content the box layout has set (<see cref="IMathSourceNode.HtmlContentSize"/>): a leaf of the formula of that size.</summary>
        static MathTokenNode BuildIsland(IMathSourceNode node, MathBuildContext context) => new()
        {
            DisplayStyle = context.DisplayStyle,
            ScriptLevel = context.ScriptLevel,
            PaintColor = ResolveColor(node, context),
            FontSizePt = context.FontSizePt,
            Kind = MathTokenKind.Text,
            // As the text of a token is: white space at its ends dropped and inside it collapsed.
            Text = string.Join(' ', node.GetTextContent().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)),
            HtmlSize = node.HtmlContentSize,
                HtmlInline = node.HtmlContentIsInline,
                HtmlUniform = node.HtmlContentIsUniformText,
        };

        static MathTokenNode BuildToken(IMathSourceNode node, MathBuildContext context, MathTokenKind kind)
        {
            var mathVariant = node.GetAttribute("mathvariant");
            var text = node.GetTextContent();
            if (kind == MathTokenKind.Identifier)
                text = ApplyAutomaticItalic(text, mathVariant);

            return new()
            {
                DisplayStyle = context.DisplayStyle,
                ScriptLevel = context.ScriptLevel,
                PaintColor = ResolveColor(node, context),
                FontSizePt = context.FontSizePt,
                Kind = kind,
                Text = text,
                MathVariant = mathVariant,
                HtmlSize = node.HtmlContentSize,
                HtmlInline = node.HtmlContentIsInline,
                HtmlUniform = node.HtmlContentIsUniformText,
            };
        }

        /// <summary>MathML Core §4.2's <c>math-auto</c> text-transform, which the UA stylesheet applies
        /// to every <c>&lt;mi&gt;</c> by default: a text node made of exactly one character is replaced
        /// by its Appendix C.1 "math italic" codepoint (<see cref="MathItalicMappings"/>), unless
        /// <c>mathvariant="normal"</c> cancels it. Only this one attribute-driven cancellation is
        /// consulted - an author overriding <c>text-transform</c> directly via CSS on <c>mi</c> (rather
        /// than the MathML <c>mathvariant</c> attribute) is not, since <see cref="IMathSourceNode"/>
        /// deliberately doesn't expose general CSS property resolution to this tree builder (see its own
        /// doc comment), and real-world markup uses <c>mathvariant="normal"</c> for this, not CSS.</summary>
        static string ApplyAutomaticItalic(string text, string? mathVariant)
        {
            if (mathVariant?.Trim() == "normal")
                return text;

            return text.Length == 1 && MathItalicMappings.TryGetItalic(text[0], out var italicCodePoint)
                ? char.ConvertFromUtf32(italicCodePoint)
                : text;
        }

        static MathTokenNode BuildOperatorToken(IMathSourceNode node, MathBuildContext context) => new()
        {
            DisplayStyle = context.DisplayStyle,
            ScriptLevel = context.ScriptLevel,
            PaintColor = ResolveColor(node, context),
            FontSizePt = context.FontSizePt,
            Kind = MathTokenKind.Operator,
            Text = node.GetTextContent(),
            HtmlSize = node.HtmlContentSize,
                HtmlInline = node.HtmlContentIsInline,
                HtmlUniform = node.HtmlContentIsUniformText,
            MathVariant = node.GetAttribute("mathvariant"),
            Form = MathAttributeParser.TryParseForm(node.GetAttribute("form")),
            Stretchy = MathAttributeParser.TryParseBool(node.GetAttribute("stretchy")),
            Symmetric = MathAttributeParser.TryParseBool(node.GetAttribute("symmetric")),
            LargeOp = MathAttributeParser.TryParseBool(node.GetAttribute("largeop")),
            MovableLimits = MathAttributeParser.TryParseBool(node.GetAttribute("movablelimits")),
            Accent = MathAttributeParser.TryParseBool(node.GetAttribute("accent")),
            Fence = MathAttributeParser.TryParseBool(node.GetAttribute("fence")),
            Separator = MathAttributeParser.TryParseBool(node.GetAttribute("separator")),
            LSpace = MathAttributeParser.TryParseLength(node.GetAttribute("lspace")),
            RSpace = MathAttributeParser.TryParseLength(node.GetAttribute("rspace")),
            MinSize = MathAttributeParser.TryParseLength(node.GetAttribute("minsize")),
            MaxSize = MathAttributeParser.TryParseLength(node.GetAttribute("maxsize")),
        };

        static MathNode BuildStyle(IMathSourceNode node, MathBuildContext context)
        {
            var styled = ApplyStyleAttributes(node, context);
            return BuildRowOrSingle([.. node.Children], styled);
        }

        static MathNode BuildFraction(IMathSourceNode node, MathBuildContext context)
        {
            var children = node.Children.ToArray();
            var numeratorSource = children.ElementAtOrDefault(0);
            var denominatorSource = children.ElementAtOrDefault(1);

            // MathML Core 3.3.2: the numerator and denominator are never in display style, and are one script level deeper only when the fraction is not
            // in display style itself (math-depth: auto-add adds one while the inherited math-style is compact) - so a fraction in display style keeps its
            // parts at full size, as TeX sets them in text style.
            var childContext = context with { ScriptLevel = context.ScriptLevel + (context.DisplayStyle ? 0 : 1), DisplayStyle = false };

            return new MathFractionNode
            {
                DisplayStyle = context.DisplayStyle,
                ScriptLevel = context.ScriptLevel,
                PaintColor = ResolveColor(node, context),
                FontSizePt = context.FontSizePt,
                Numerator = numeratorSource is not null ? BuildNode(numeratorSource, childContext) : EmptyRow(childContext),
                Denominator = denominatorSource is not null ? BuildNode(denominatorSource, childContext with { Cramped = true }) : EmptyRow(childContext with { Cramped = true }),
                LineThickness = MathAttributeParser.TryParseLength(node.GetAttribute("linethickness")),
                Bevelled = MathAttributeParser.TryParseBool(node.GetAttribute("bevelled")) ?? false,
            };
        }

        static MathNode BuildRadical(IMathSourceNode node, MathBuildContext context, bool hasIndex)
        {
            var children = node.Children.ToArray();

            if (!hasIndex)
            {
                // msqrt: an implicit mrow over ALL children, same displaystyle/scriptlevel as this node.
                return new MathRadicalNode
                {
                    DisplayStyle = context.DisplayStyle,
                    ScriptLevel = context.ScriptLevel,
                    PaintColor = ResolveColor(node, context),
                    FontSizePt = context.FontSizePt,
                    Radicand = BuildRowOrSingle(children, context with { Cramped = true }),
                    Index = null,
                };
            }

            // mroot: exactly two arguments - the radicand (same context as this node) and the index
            // (two scriptlevels deeper, never in displaystyle - MathML 3 §3.3.4).
            var radicandSource = children.ElementAtOrDefault(0);
            var indexSource = children.ElementAtOrDefault(1);
            var indexContext = context with { ScriptLevel = context.ScriptLevel + 2, DisplayStyle = false, Cramped = true };

            return new MathRadicalNode
            {
                DisplayStyle = context.DisplayStyle,
                ScriptLevel = context.ScriptLevel,
                PaintColor = ResolveColor(node, context),
                FontSizePt = context.FontSizePt,
                Radicand = radicandSource is not null ? BuildNode(radicandSource, context with { Cramped = true }) : EmptyRow(context with { Cramped = true }),
                Index = indexSource is not null ? BuildNode(indexSource, indexContext) : null,
            };
        }

        static MathNode BuildScript(IMathSourceNode node, MathBuildContext context, bool hasSub, bool hasSup)
        {
            var children = node.Children.ToArray();
            int i = 0;
            var baseSource = children.ElementAtOrDefault(i++);
            var subSource = hasSub ? children.ElementAtOrDefault(i++) : null;
            var supSource = hasSup ? children.ElementAtOrDefault(i) : null;

            // MathML 3 §3.3.4: sub/superscripts are laid out one scriptlevel deeper and never in
            // displaystyle; the base keeps the surrounding context unchanged.
            var scriptContext = context with { ScriptLevel = context.ScriptLevel + 1, DisplayStyle = false };

            return new MathScriptNode
            {
                DisplayStyle = context.DisplayStyle,
                ScriptLevel = context.ScriptLevel,
                PaintColor = ResolveColor(node, context),
                FontSizePt = context.FontSizePt,
                Base = baseSource is not null ? BuildNode(baseSource, context) : EmptyRow(context),
                Sub = subSource is not null ? BuildNode(subSource, scriptContext with { Cramped = true }) : null,
                Sup = supSource is not null ? BuildNode(supSource, scriptContext) : null,
            };
        }

        static bool? ScriptAccent(IMathSourceNode? script, bool? declared)
        {
            if (declared is not null || script is not { Name: "mo" })
                return declared;

            return MathAttributeParser.TryParseBool(script.GetAttribute("accent")) ?? (MathOperators.IsAccentCharacter(script.GetTextContent().Trim()) ? true : null);
        }

        static MathNode BuildUnderOver(IMathSourceNode node, MathBuildContext context, bool hasUnder, bool hasOver)
        {
            var children = node.Children.ToArray();
            int i = 0;
            var baseSource = children.ElementAtOrDefault(i++);
            var underSource = hasUnder ? children.ElementAtOrDefault(i++) : null;
            var overSource = hasOver ? children.ElementAtOrDefault(i) : null;

            // The element's own attribute decides; without one a script that is an operator is an accent when it says so or when it is one of the characters that are
            // accents (MathML 3's dictionary, which Core drops but WebKit keeps; see MathOperators.IsAccentCharacter).
            var accentOverride = ScriptAccent(overSource, MathAttributeParser.TryParseBool(node.GetAttribute("accent")));
            var accentUnderOverride = ScriptAccent(underSource, MathAttributeParser.TryParseBool(node.GetAttribute("accentunder")));

            // MathML 3 §3.3.4: a non-accent under/overscript is laid out one scriptlevel deeper and
            // never in displaystyle (the same rule as a limit); an accent is laid out at the surrounding
            // size, unshrunk. Whether a given script is treated as an accent depends on the *core
            // operator*'s own `accent` property when not overridden here - that's font/operator-
            // dictionary knowledge MathLayoutEngine has and this tree-building pass doesn't, so build
            // both the scaled and unscaled shape decision as "scaled unless this node's own explicit
            // accent(under) override says otherwise"; MathLayoutEngine still re-checks the core operator
            // for the common case where no explicit override is present (see its own remarks).
            var underContext = accentUnderOverride == true
                ? context
                : context with { ScriptLevel = context.ScriptLevel + 1, DisplayStyle = false };
            var overContext = accentOverride == true
                ? context
                : context with { ScriptLevel = context.ScriptLevel + 1, DisplayStyle = false };

            return new MathUnderOverNode
            {
                DisplayStyle = context.DisplayStyle,
                ScriptLevel = context.ScriptLevel,
                PaintColor = ResolveColor(node, context),
                FontSizePt = context.FontSizePt,
                // The base of an accented over script is cramped (the user-agent sheet: [accent=true] > :first-child).
                Base = baseSource is not null ? BuildNode(baseSource, hasOver && accentOverride == true ? context with { Cramped = true } : context) : EmptyRow(context),
                Under = underSource is not null ? BuildNode(underSource, underContext) : null,
                Over = overSource is not null ? BuildNode(overSource, overContext) : null,
                AccentOverride = accentOverride,
                AccentUnderOverride = accentUnderOverride,
            };
        }

        // MathML Core 3.4.7: a base, then pairs of scripts, then optionally one mprescripts followed by pairs; anything else lays out as an mrow.
        static bool IsValidMultiscripts(IMathSourceNode node)
        {
            var children = node.Children.ToArray();
            if (children.Length == 0 || children[0].Name == "mprescripts")
                return false;

            var marker = Array.FindIndex(children, 1, c => c.Name == "mprescripts");
            if (marker < 0)
                return (children.Length - 1) % 2 == 0;

            return (marker - 1) % 2 == 0 && (children.Length - marker - 1) % 2 == 0
                && !children.Skip(marker + 1).Any(c => c.Name == "mprescripts");
        }

        static MathNode BuildMultiscripts(IMathSourceNode node, MathBuildContext context)
        {
            var children = node.Children.ToArray();
            var baseSource = children.ElementAtOrDefault(0);
            var scriptContext = context with { ScriptLevel = context.ScriptLevel + 1, DisplayStyle = false };

            MathNode? prescriptsMarker = null;
            var postPairs = new List<MathScriptPair>();
            var prePairs = new List<MathScriptPair>();
            var target = postPairs;

            // Remaining children after the base come in (sub, sup) pairs, until an optional
            // <mprescripts/> marker switches the rest into prescript pairs (MathML 3 §3.4.7). Either
            // half of a pair may be the placeholder <none/>, which contributes null.
            for (int i = 1; i < children.Length; i += 2)
            {
                if (children[i].Name == "mprescripts")
                {
                    if (children[i].Box is { } markerBox && prescriptsMarker is null)
                    {
                        prescriptsMarker = new MathRowNode
                        {
                            DisplayStyle = context.DisplayStyle,
                            ScriptLevel = context.ScriptLevel,
                            PaintColor = ResolveColor(node, context),
                            FontSizePt = context.FontSizePt,
                            Children = [],
                            Origin = markerBox,
                        };
                    }

                    target = prePairs;
                    i -= 1; // no pair consumed - realign so the next iteration starts right after the marker
                    continue;
                }

                var subSource = children[i];
                var supSource = children.ElementAtOrDefault(i + 1);

                var sub = subSource.Name == "none" ? null : BuildNode(subSource, scriptContext with { Cramped = true });
                var sup = supSource is null || supSource.Name == "none" ? null : BuildNode(supSource, scriptContext);
                target.Add(new MathScriptPair(sub, sup));
            }

            return new MathMultiscriptsNode
            {
                DisplayStyle = context.DisplayStyle,
                ScriptLevel = context.ScriptLevel,
                PaintColor = ResolveColor(node, context),
                FontSizePt = context.FontSizePt,
                Base = baseSource is not null ? BuildNode(baseSource, context) : EmptyRow(context),
                PostScripts = postPairs,
                PreScripts = prePairs,
                PrescriptsMarker = prescriptsMarker,
            };
        }

        static MathNode BuildTable(IMathSourceNode node, MathBuildContext context)
        {
            // MathML 3 §3.3.4: table cells default to displaystyle=false regardless of the table's own.
            var cellContext = context with { DisplayStyle = MathAttributeParser.ParseDisplayStyle(node.GetAttribute("displaystyle"), false) };
            var columnAlign = node.GetAttribute("columnalign");
            var rowAlign = node.GetAttribute("rowalign");

            var rows = node.Children.Where(c => c.Name is "mtr" or "mlabeledtr")
                .Select(row => BuildTableRow(row, cellContext))
                .ToArray();

            return new MathTableNode
            {
                DisplayStyle = context.DisplayStyle,
                ScriptLevel = context.ScriptLevel,
                PaintColor = ResolveColor(node, context),
                FontSizePt = context.FontSizePt,
                Rows = rows,
                ColumnAlign = columnAlign,
                RowAlign = rowAlign,
            };
        }

        static MathTableRowNode BuildTableRow(IMathSourceNode row, MathBuildContext cellContext)
        {
            var cellSources = row.Children.ToArray();
            MathTableCellNode? label = null;
            int start = 0;

            if (row.Name == "mlabeledtr" && cellSources.Length > 0)
            {
                label = BuildTableCell(cellSources[0], cellContext);
                start = 1;
            }

            var cells = cellSources.Skip(start).Select(c => BuildTableCell(c, cellContext)).ToArray();
            return new MathTableRowNode
            {
                DisplayStyle = cellContext.DisplayStyle,
                ScriptLevel = cellContext.ScriptLevel,
                PaintColor = cellSources.Length > 0 ? ResolveColor(cellSources[0], cellContext) : PaintColor.Empty,
                FontSizePt = cellContext.FontSizePt,
                Cells = cells,
                Label = label,
                Origin = row.Box,
            };
        }

        static MathTableCellNode BuildTableCell(IMathSourceNode cellSource, MathBuildContext cellContext)
        {
            // A bare mtd's own child, per MathML Core, is itself already the "mtd" element (mtable's
            // rows/cells are structural, not free-form) - but a plain non-mtd child (malformed markup)
            // is tolerated by treating it as its own cell content directly.
            var isMtd = cellSource.Name == "mtd";
            var contentChildren = isMtd ? cellSource.Children.ToArray() : [cellSource];

            return new MathTableCellNode
            {
                DisplayStyle = cellContext.DisplayStyle,
                ScriptLevel = cellContext.ScriptLevel,
                PaintColor = ResolveColor(cellSource, cellContext),
                FontSizePt = cellContext.FontSizePt,
                Content = BuildRowOrSingle(contentChildren, cellContext),
                Origin = isMtd ? cellSource.Box : null,
                ColumnAlign = isMtd ? cellSource.GetAttribute("columnalign") : null,
                RowAlign = isMtd ? cellSource.GetAttribute("rowalign") : null,
                ColumnSpan = isMtd ? SpanOf(cellSource.GetAttribute("columnspan"), 1, 1000, 1) : 1,
                RowSpan = isMtd ? SpanOf(cellSource.GetAttribute("rowspan"), 0, 65534, 1) : 1,
            };
        }

        // A span attribute: a non-negative integer, held between the limits; anything else is the default.
        static int SpanOf(string? text, int min, int max, int fallback) =>
            text is not null && int.TryParse(text.Trim(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var value) ? Math.Clamp(value, min, max) : fallback;

        // An mspace length: a percentage refers to nothing here, so it is the same as none.
        static MathLength SpaceLength(string? text) =>
            MathAttributeParser.TryParseLength(text) is { Unit: not MathLengthUnit.Percent } length ? length : MathLength.Zero;

        static MathNode BuildSpace(IMathSourceNode node, MathBuildContext context) => new MathSpaceNode
        {
            DisplayStyle = context.DisplayStyle,
            ScriptLevel = context.ScriptLevel,
            PaintColor = ResolveColor(node, context),
            FontSizePt = context.FontSizePt,
            Width = SpaceLength(node.GetAttribute("width")),
            Height = SpaceLength(node.GetAttribute("height")),
            Depth = SpaceLength(node.GetAttribute("depth")),
            LineHeight = node.DeclaredLineHeight,
        };

        static MathNode BuildPhantom(IMathSourceNode node, MathBuildContext context) => new MathPhantomNode
        {
            DisplayStyle = context.DisplayStyle,
            ScriptLevel = context.ScriptLevel,
            PaintColor = ResolveColor(node, context),
            FontSizePt = context.FontSizePt,
            Content = BuildRowOrSingle([.. node.Children], context),
        };

        static MathNode BuildPadded(IMathSourceNode node, MathBuildContext context) => new MathPaddedNode
        {
            DisplayStyle = context.DisplayStyle,
            ScriptLevel = context.ScriptLevel,
            PaintColor = ResolveColor(node, context),
            FontSizePt = context.FontSizePt,
            Content = BuildRowOrSingle([.. node.Children], context),
            Width = node.GetAttribute("width"),
            Height = node.GetAttribute("height"),
            Depth = node.GetAttribute("depth"),
            LSpace = node.GetAttribute("lspace"),
            VOffset = node.GetAttribute("voffset"),
        };

        static MathNode BuildEnclose(IMathSourceNode node, MathBuildContext context) => new MathEncloseNode
        {
            DisplayStyle = context.DisplayStyle,
            ScriptLevel = context.ScriptLevel,
            PaintColor = ResolveColor(node, context),
            FontSizePt = context.FontSizePt,
            Content = BuildRowOrSingle([.. node.Children], context),
            Notation = node.GetAttribute("notation") ?? "longdiv",
        };

        static MathNode BuildError(IMathSourceNode node, MathBuildContext context) => new MathErrorNode
        {
            DisplayStyle = context.DisplayStyle,
            ScriptLevel = context.ScriptLevel,
            PaintColor = ResolveColor(node, context),
            FontSizePt = context.FontSizePt,
            Content = BuildRowOrSingle([.. node.Children], context),
        };

        /// <summary>Renders only the selected (or, absent a valid <c>selection</c>, the first) child of
        /// <c>&lt;maction&gt;</c> (MathML 3 §3.7, reduced to this minimal behavior by MathML Core - PDF
        /// has no notion of the toggle/tooltip/statusline interactivity the other action types imply).
        /// An <c>&lt;maction&gt;</c> with no children renders as an empty row.</summary>
        static MathNode BuildAction(IMathSourceNode node, MathBuildContext context)
        {
            // MathML Core 3.7: the layout is an mrow's of the children that are displayed - the first, unless an author's display says otherwise (the user agent hides the others);
            // the actiontype and selection attributes of MathML 3 are not used.
            var children = DisplayedChildren(node);
            return children.Count == 0 ? EmptyRow(context) : BuildRowOrSingle(children, context);
        }

        /// <summary>The children of a <c>semantics</c> or <c>maction</c> that are displayed. An element with a box says so by its computed <c>display</c>; one without (the formula read straight from the source) shows its first child only.</summary>
        static IReadOnlyList<IMathSourceNode> DisplayedChildren(IMathSourceNode node)
        {
            var all = node.Children.ToArray();
            return [.. all.Where((child, index) => child.Box is { } box ? box.DerivedStyle.ActualDisplay != PeachBrackets.Css.Keywords.None : index == 0)];
        }

        static MathRowNode EmptyRow(MathBuildContext context) => new()
        {
            DisplayStyle = context.DisplayStyle,
            ScriptLevel = context.ScriptLevel,
            PaintColor = PaintColor.Empty,
            FontSizePt = context.FontSizePt,
            Children = [],
        };
    }
}
