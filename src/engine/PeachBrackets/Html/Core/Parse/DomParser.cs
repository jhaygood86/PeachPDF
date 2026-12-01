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

using PeachPDF;
using PeachBrackets.Css;
using PeachDrawing.Core;
using PeachBrackets.Html.Animation;
using PeachBrackets.Html.Dom;
using PeachBrackets.Html.Entities;
using PeachBrackets.Html.Handlers;
using PeachBrackets.Html.Utils;
using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace PeachBrackets.Html.Parse
{
    /// <summary>
    /// Handle css DOM tree generation from raw html and stylesheet.
    /// </summary>
    internal sealed partial class DomParser
    {
        /// <summary>The deprecated presentational <c>border</c> HTML attribute always resolves to a solid
        /// border style - shared to avoid re-parsing the literal at each call site.</summary>
        private static readonly CssProperty<LineStyle> SolidBorderStyle =
            CssProperty<LineStyle>.FromValue(Keywords.Solid, LineStyle.Solid);

        /// <summary>
        /// Parser for CSS
        /// </summary>
        private readonly CssParser _cssParser;

        /// <summary>
        /// Init.
        /// </summary>
        public DomParser(CssParser cssParser)
        {
            ArgumentNullException.ThrowIfNull(cssParser);

            _cssParser = cssParser;
        }

        // Numbers the elements in document order, before the cascade adds boxes of its own (generated content, anonymous wrappers).
        private static void NumberElements(CssBox box, int[] next)
        {
            if (box.HtmlTag is { } tag)
                tag.SourceOrdinal = next[0]++;

            // A formula that holds its elements as source (not as boxes) numbers them too, in document order, so a state that is kept by ordinal reaches them
            // and the ordinals a script counts are the ones the engine does.
            if (box is CssBoxMath math)
                math.NumberSourceElements(next);

            // The order is the DOM's, shadow trees included: an element, then its shadow tree, then its light children. The numbering runs before the
            // flat tree is made, which leaves the light children no slot takes out of it, so they keep their numbers only by being numbered here.
            if (box.ShadowRoot is { } shadow)
            {
                foreach (var child in shadow.Root.Boxes)
                    NumberElements(child, next);
            }

            foreach (var child in box.Boxes)
                NumberElements(child, next);
        }

        // The registry the document built, with the entries of another that it lacks.
        private static Dictionary<TKey, TValue> MergeRegistry<TKey, TValue>(IReadOnlyDictionary<TKey, TValue> document, IReadOnlyDictionary<TKey, TValue> other)
            where TKey : notnull
        {
            var merged = new Dictionary<TKey, TValue>(document);
            foreach (var (key, value) in other)
                merged.TryAdd(key, value);

            return merged;
        }

        // A text area's text is its value: the control holds it the way an input holds its value attribute, so it is read and edited the same way
        // and is not flowed as content. HTML drops one line break straight after the start tag.
        private static void SeedTextAreaValues(CssBox box)
        {
            if (box is CssBoxFormField { IsTextArea: true, HtmlTag: { } tag })
            {
                var text = (CssContentEngine.ExtractText(box) ?? string.Empty).Replace("\r\n", "\n");
                if (text.StartsWith('\n'))
                    text = text[1..];

                tag.SetAttribute("value", text);
                return;
            }

            foreach (var child in box.Boxes)
                SeedTextAreaValues(child);
        }

        // What a host changed on elements since the source was loaded goes onto the tags before anything reads them.
        private static void ApplyAttributeOverrides(CssBox box, HtmlContainerInt container)
        {
            var overrides = container.AttributeOverrides;
            var byOrdinal = container.OrdinalAttributeOverrides;
            if (overrides is not { Count: > 0 } && byOrdinal is not { Count: > 0 })
                return;

            void Visit(CssBox current)
            {
                Dictionary<string, string?>? changes = null;
                if (current.HtmlTag is { } tag && ((tag.Node is { } node && overrides is not null && overrides.TryGetValue(node, out changes))
                    || (tag.SourceOrdinal >= 0 && byOrdinal is not null && byOrdinal.TryGetValue(tag.SourceOrdinal, out changes))))
                {
                    foreach (var (name, value) in changes)
                    {
                        if (value is null)
                            tag.RemoveAttribute(name);
                        else
                            tag.SetAttribute(name, value);
                    }
                }

                foreach (var child in current.Boxes)
                    Visit(child);
            }

            Visit(box);
        }

        /// <summary>
        /// Generate css tree by parsing the given html and applying the given css style data on it.
        /// </summary>
        /// <param name="html">the html to parse</param>
        /// <param name="htmlContainer">the html container to use for reference resolve</param>
        /// <param name="cssData">the css data to use</param>
        /// <param name="containerSizes">Every eligible <c>@container</c> query container's resolved size
        /// from the previous layout pass, or <c>null</c> on the container-query convergence loop's first
        /// pass (<see cref="HtmlContainerInt.PerformLayout"/>) - every <c>@container</c> condition then
        /// evaluates false, the correct bootstrap. <c>null</c> for every caller that isn't that loop.</param>
        /// <returns>the root of the generated tree</returns>
        public async ValueTask<(CssBox cssBox, CssData cssData, HtmlDocumentMetadata metadata)> GenerateCssTree(string html, HtmlContainerInt htmlContainer, CssData cssData, ContainerQuerySizes? containerSizes = null)
        {
            CssBox.ClearCounter();
            CssBox root;
            DocumentMode mode;
            using (EngineTelemetry.Source.StartActivity("html.parse"))
            {
                // The boxes are made while the text is parsed, before they belong to the container, so what they need of it is said here (the parse does not yield).
                CssBox.CanvasSubtreesWanted = htmlContainer.LayoutCanvasSubtrees;
                try
                {
                    if (htmlContainer.DocumentSyntax == DocumentSyntax.Xml)
                    {
                        root = XhtmlParser.ParseDocument(html, out mode);
                        htmlContainer.BindParsedElements(html, root);
                    }
                    else if (htmlContainer.ScriptHost is not null)
                    {
                        root = HtmlParser.ParseDocument(html, out mode, document: true, scripting: true);
                        htmlContainer.BindParsedElements(html, root);
                    }
                    else
                    {
                        // The markup becomes a DOM, and the layout tree is made from that. The DOM stays with the container, so the next load of the same markup
                        // (a restyle, the next container query pass) makes its boxes from the same elements.
                        var document = htmlContainer.MarkupDocumentFor(html) ?? HtmlDomParser.ParseDocument(html);
                        htmlContainer.RetainMarkupDocument(html, document);
                        mode = document.Mode;
                        root = LayoutTreeBuilder.Build(document, HtmlParser.KeepMathTokenText.Value, mathAsSource: !HtmlParser.ParseMathAsBoxes.Value);
                    }
                }
                finally
                {
                    CssBox.CanvasSubtreesWanted = false;
                }
            }

            // LaTeX in the document becomes MathML before anything reads the tree (a page the scripts changed was rewritten before they ran).
            if (htmlContainer.EnableTexMath)
                TexMathRewriter.Rewrite(root, htmlContainer.ScriptHost is not null);

            return await GenerateCssTreeFromRoot(root, mode, htmlContainer, cssData, containerSizes);
        }

        /// <summary>
        /// Styles and corrects a document tree that already exists, the way <see cref="GenerateCssTree"/> does one it has just parsed: the tree
        /// is the document, so nothing here reads markup. The passes below rebuild and re-parent boxes, give them anonymous wrappers,
        /// generated boxes and display: contents splicing, and write resolved state back onto their tags, so the tree is changed for good:
        /// a caller that keeps its own live tree passes a clone of it.
        /// </summary>
        /// <param name="root">the root of the tree (a block box over the document's elements); it is the tree the container ends up holding</param>
        /// <param name="mode">the document's mode, as the parser would have reported it</param>
        /// <param name="htmlContainer">the html container to use for reference resolve</param>
        /// <param name="cssData">the css data to use</param>
        /// <param name="containerSizes">see <see cref="GenerateCssTree"/></param>
        /// <returns>the root of the generated tree</returns>
        public async ValueTask<(CssBox cssBox, CssData cssData, HtmlDocumentMetadata metadata)> GenerateCssTreeFromRoot(CssBox root, DocumentMode mode, HtmlContainerInt htmlContainer, CssData cssData, ContainerQuerySizes? containerSizes = null)
        {
            // Before anything reads it: the style sheets' @media block for quirks mode, selector matching and layout all go by it.
            htmlContainer.DocumentMode = htmlContainer.DocumentModeOverride ?? mode;

            NumberElements(root, new int[1]);
            SeedTextAreaValues(root);
            ApplyAttributeOverrides(root, htmlContainer);
            var hasShadowTrees = ShadowTrees.Contains(root);
            if (hasShadowTrees)
            {
                foreach (var shadow in ShadowTrees.Roots(root))
                {
                    SeedTextAreaValues(shadow.Root);
                    ApplyAttributeOverrides(shadow.Root, htmlContainer);
                }
            }
            root.IsRoot = true;
            root.HtmlContainer = htmlContainer;

            // Must happen before CorrectTextBoxes (below) parses every text box's words - hyphens:auto
            // needs to know the document's language (see CssBox.ParseToWords) at that point, not after
            // this whole method returns. Root is a synthetic wrapper box, not the document's actual
            // <html> element, so it must be located by tag name.
            var htmlBox = DomUtils.GetBoxByTagName(root, "html");
            var lang = htmlBox?.HtmlTag?.TryGetAttribute("lang", "");
            htmlContainer.DocumentLanguage = string.IsNullOrEmpty(lang) ? htmlContainer.DefaultLanguage : lang;

            var metadata = ExtractMetadata(root);

            cssData = await PrepareStyleSheetsAsync(root, htmlContainer, cssData, hasShadowTrees);
            var mediaType = string.IsNullOrEmpty(htmlContainer.Media) ? "print" : htmlContainer.Media;
            var media = MediaQueryContext.FromContainer(htmlContainer, mediaType);
            var cssValueParser = new CssValueParser(htmlContainer.RenderContext);

            // The style sheets are collected from the tree as the DOM has it; from here on the tree is the one layout builds boxes from, which has the
            // shadow trees in the places of their hosts' children.
            if (hasShadowTrees)
                ShadowTrees.Flatten(root);

            // Must run before CascadeApplyStyles: it resolves dir="auto" (and <bdi>'s implicit auto
            // default) to a literal ltr/rtl value written back onto the element's own attribute set, so
            // the result rides the existing, correctly-ordered UA-stylesheet [dir] attribute-selector
            // rules (see CssDefaults.DefaultStyleSheet) at normal UA priority instead of needing its own
            // imperative override. It needs each text box's still-raw string (before CorrectTextBoxes/
            // ParseToWords splits it into words), so it must run before those too.
            ResolveAutoDirectionality(root);

            // The cascade (CascadeApplyStyles) still recurses into an inline <svg>'s descendants on
            // purpose - inline SVG participates in the document cascade, and its shape boxes need their
            // custom properties (--x) populated for var() to resolve. Likewise CorrectTextBoxes only
            // strips whitespace-only text boxes / parses words and never reparents element boxes, so it
            // can't corrupt the structure SvgTreeBuilder reads. The *restructuring* passes below
            // (block/inline/anonymous-table normalization) DO reparent boxes, so each guards against
            // descending into a CssBoxSvg - see their `if (box is CssBoxSvg) return;` and issue #159.
            // Cleared here rather than by Clear(), which returns early for a container that never had a
            // tree: the cascade below re-records every display: contents element it meets.
            htmlContainer.DisplayContentsShells.Clear();
            using (var cascadeActivity = EngineTelemetry.Source.StartActivity("css.cascade"))
            {
                // From the root, so the filter holds the whole path above every box the walk reaches.
                Span<byte> ancestorCounters = stackalloc byte[AncestorBloomFilter.CounterCount];
                var ancestors = new AncestorBloomFilter(ancestorCounters);
                // With the element cascade on, the boxes of the elements of the DOM they were made from take their style from it (see ElementCascade) instead of cascading themselves.
                var savedElementCascade = ActiveElementCascade.Value;
                var savedDirection = PeachBrackets.Dom.Element.ResolveDirectionForMatching;
                var savedOverrides = PeachBrackets.Dom.Element.MatchingOverrides;
                if (UseElementCascade.Value ?? ElementCascadeByDefault)
                {
                    ActiveElementCascade.Value = new ElementCascade(htmlContainer, cssValueParser, cssData, media, containerSizes);
                    PeachBrackets.Dom.Element.ResolveDirectionForMatching = true;
                    PeachBrackets.Dom.Element.MatchingOverrides = htmlContainer.AttributeOverrides;
                }

                try
                {
                    CascadeApplyStylesAlongPath(cssValueParser, root, cssData, media, ref ancestors, containerSizes, htmlContainer.DisplayContentsShells);
                }
                finally
                {
                    ActiveElementCascade.Value = savedElementCascade;
                    PeachBrackets.Dom.Element.ResolveDirectionForMatching = savedDirection;
                    PeachBrackets.Dom.Element.MatchingOverrides = savedOverrides;
                }

                // How often an element took its style from the matched-properties cache, for a host that wants to know whether it is paying off.
                cascadeActivity?.SetTag("matched.hits", cssValueParser.MatchedProperties.Hits);
                cascadeActivity?.SetTag("matched.misses", cssValueParser.MatchedProperties.Misses);
                cascadeActivity?.SetTag("matched.entries", cssValueParser.MatchedProperties.Count);
            }

            ResetFloatsInFormulas(root, inFormula: false, inBoxLayout: false);

            // vi/vb unit resolution (CssBox.GetViewportUnitBasis) needs the root element's own resolved
            // writing-mode (CSS Values and Units 4 §6.2) - read now, only once per document, reusing the
            // same htmlBox lookup DocumentLanguage above already did, rather than re-walking the DOM on
            // every length resolution. Must come after CascadeApplyStyles - htmlBox.WritingMode isn't
            // resolved yet at the DocumentLanguage assignment above.
            htmlContainer.RootWritingMode = htmlBox?.WritingMode.Value ?? WritingMode.HorizontalTb;

            // The page context's em/rem basis is the real <html> element's font (css-values-4 §6.1.1,
            // css-page-3 §3), which only exists once the cascade above has run - the first resolve, before
            // it, can see only the synthetic wrapper's default font. Reading the html box's font any earlier
            // would memoize the default on it (DerivedStyle.ActualFont caches on first read), which is why
            // this is a second resolve rather than a moved one.
            if (htmlBox is not null && !htmlContainer.Continuous)
            {
                var rootFontPt = htmlBox.GetEmHeight();
                if (htmlContainer.PageLengthContext is not { } captured || Math.Abs(captured.RemPt - rootFontPt) > 0.001)
                {
                    CascadeApplyPageStyles(htmlContainer, root, cssData, rootFontPt: rootFontPt);
                }
            }

            EnsureListItemMarkers(cssValueParser, root, cssData, media, containerSizes);

            ApplyFirstLetterPseudoElements(cssValueParser, root, cssData, media, containerSizes);

            // Must run after the cascade (it reads each box's resolved Direction/UnicodeBidi) and
            // before CorrectTextBoxes (the first place that calls CssBox.ParseToWords, which consults
            // the per-box level arrays this assigns).
            CssBidiParagraphResolver.AssignBidiLevels(root);

            // After everything above, which reads the as-authored tree (selector matching already ran in
            // the cascade; the table attribute, marker, first-letter and bidi passes each need the
            // element's own place in it), and before every pass below, which must see the tree as box
            // generation does: "as if it had been replaced in the element tree by its contents".
            FlattenDisplayContents(htmlContainer.DisplayContentsShells, cssValueParser);

            // Before the first pass that reads a box's text (it would parse words nobody will see): what content-visibility: hidden skips is not generated.
            SkipHiddenContents(root);

            CorrectTextBoxes(root);

            WrapDetailsContents(root);

            CorrectReplacedElementBoxes(root);

            CorrectLineBreaksBlocks(root);

            CorrectInlineBoxesParent(root);

            CorrectAbsolutelyPositionedInlineElements(root);

            CorrectBlockInsideInline(root);

            CorrectInlineBoxesParent(root);

            // Must run after every pass above that can still split or re-shape an inline formatting
            // context (CorrectBlockInsideInline, the second CorrectInlineBoxesParent) - otherwise a run
            // this pass joins across could be split apart again afterward, or a run it left alone could
            // still be merged into one it never saw. Before CorrectAnonymousTables, which only reshapes
            // table structure and has no bearing on inline text adjacency.
            CollapseWhitespaceAcrossInlineBoundaries(root);

            CorrectAnonymousTables(root);

            HoistNestedColumnSpanners(root);

            CorrectForeignObjectContent(root);
            CorrectMathTokenContent(root);

            // Last, deliberately: a float:footnote box must first ride through every correction pass
            // above as an ordinary tree member - an author can put arbitrary HTML (nested inline markup,
            // tables, its own generated content/counters) inside a footnote body, and those passes need
            // real ancestor context to do their job. Detaching earlier risks them misbehaving against an
            // already-detached subtree with no live parent. See DetachFootnoteBodies's own remarks.
            htmlContainer.FootnoteCalls.Clear();
            DetachFootnoteBodies(root, htmlContainer, cssValueParser, cssData, media, containerSizes);

            // Unlike a footnote, a css-page-floats box (float: top/bottom/top-bottom/snap) is never
            // detached - it has no numbered call to leave behind, so it simply stays where the parser put
            // it and HtmlContainerInt.ResolvePageFloatsForThisAttempt discovers its landing page from its
            // own (ordinary block-flow) Location once layout has run. This only needs a plain discovery
            // list, built once here alongside FootnoteCalls for the same reason: cheap to walk once at
            // parse time versus re-walking the whole tree on every layout attempt.
            htmlContainer.PageFloats.Clear();
            CollectPageFloats(root, htmlContainer);

            return (root, cssData, metadata);
        }

        /// <summary>
        /// Runs the box-structure passes <see cref="GenerateCssTree"/> skips inside an inline <c>&lt;svg&gt;</c> over the
        /// HTML held by each <c>&lt;foreignObject&gt;</c>, which - unlike the rest of the SVG - is laid out by the ordinary
        /// box pipeline and so needs the anonymous block/inline/table boxes it expects. The foreignObject is the root
        /// of each run, standing in for the block container it behaves as. A nested <c>&lt;svg&gt;</c> inside that HTML
        /// is skipped by the passes themselves, as at the document root.
        /// </summary>
        /// <summary>
        /// The same box-structure passes, for the HTML held by a token of a formula (<c>mtext</c> with a <c>span</c> in it, or an <c>annotation</c> given a display), which the
        /// formula lays out with the ordinary box pipeline as <see cref="CorrectForeignObjectContent"/>'s content is: its children are blockified, so text beside an element
        /// needs the anonymous block that the pipeline expects, or it is not laid out at all. The token is the root of each run, standing in for the block container it behaves as.
        /// </summary>
        /// <summary>
        /// A float does not apply to an element of a formula that has a math display (MathML Core 4.1: the computed value is <c>none</c>), which is the user agent's <c>display</c> for them
        /// all. An element an author gave a display of CSS's own (<c>block</c>, <c>inline-block</c>, <c>flex</c>...) is laid out as a box, and so are the elements in it, whose floats stay.
        /// The user agent's <c>float: none</c> is not <c>!important</c>, so an author's float is there to be undone for the rest.
        /// </summary>
        private static void ResetFloatsInFormulas(CssBox box, bool inFormula, bool inBoxLayout)
        {
            foreach (var child in box.Boxes.ToArray())
            {
                if (child is CssBoxMath)
                {
                    ResetFloatsInFormulas(child, inFormula: true, inBoxLayout: false);
                    continue;
                }

                if (inFormula && !inBoxLayout && child.IsWithinForeignContent)
                {
                    if ((child.Display.Value is DisplayMode.Block or DisplayMode.InlineBlock or DisplayMode.FlowRoot or DisplayMode.Flex or DisplayMode.InlineFlex or DisplayMode.Grid) && child.Position.Value == PeachBrackets.Css.PositionMode.Static)
                    {
                        ResetFloatsInFormulas(child, inFormula: true, inBoxLayout: true);
                        continue;
                    }

                    if (child.Float.Value != Floating.None)
                        child.SetGeneratedFloat(CssProperty<Floating>.FromValue(Keywords.None, Floating.None));
                }

                ResetFloatsInFormulas(child, inFormula, inBoxLayout);
            }
        }

        private static void CorrectMathTokenContent(CssBox box, bool inMath = false)
        {
            foreach (var child in box.Boxes.ToArray())
            {
                if (child.IsWithinForeignContent
                    && ((child.HtmlTag?.Name is "mi" or "mo" or "mn" or "mtext" or "ms" or "annotation" or "annotation-xml" && child.Boxes.Any(c => c.HtmlTag is not null && !c.IsWithinForeignContent))
                        || (child.HtmlTag?.Name is "annotation" or "annotation-xml" && child.DerivedStyle.ActualDisplay != Keywords.None && child.Boxes.Any(c => c.HtmlTag is not null))
                        || (inMath && (child.Display.Value is DisplayMode.Block or DisplayMode.InlineBlock or DisplayMode.FlowRoot or DisplayMode.Flex or DisplayMode.InlineFlex or DisplayMode.Grid) && child.Position.Value == PeachBrackets.Css.PositionMode.Static && child.Boxes.Any(c => c.HtmlTag is not null))))
                {
                    WrapDetailsContents(child);
                    CorrectReplacedElementBoxes(child);
                    CorrectLineBreaksBlocks(child);
                    CorrectInlineBoxesParent(child);
                    CorrectAbsolutelyPositionedInlineElements(child);
                    CorrectBlockInsideInline(child);
                    CorrectInlineBoxesParent(child);
                    CollapseWhitespaceAcrossInlineBoundaries(child);
                    CorrectAnonymousTables(child);
                }

                CorrectMathTokenContent(child, inMath || child is CssBoxMath);
            }
        }

        private static void CorrectForeignObjectContent(CssBox box)
        {
            foreach (var child in box.Boxes.ToArray())
            {
                if (child.HtmlTag?.Name == "foreignObject" && box.IsWithinForeignContent)
                {
                    WrapDetailsContents(child);
                    CorrectReplacedElementBoxes(child);
                    CorrectLineBreaksBlocks(child);
                    CorrectInlineBoxesParent(child);
                    CorrectAbsolutelyPositionedInlineElements(child);
                    CorrectBlockInsideInline(child);
                    CorrectInlineBoxesParent(child);
                    CollapseWhitespaceAcrossInlineBoundaries(child);
                    CorrectAnonymousTables(child);

                    // Not just the foreignObject: an <svg> inside its HTML holds foreignObjects of its own.
                    CorrectForeignObjectContent(child);
                }
                else
                {
                    CorrectForeignObjectContent(child);
                }
            }
        }

        /// <summary>
        /// Matches and applies a document-level stylesheet's ordinary style rules (<c>IDocumentBuilder.Stylesheet</c>) against an already-built, already-styled declarative
        /// <see cref="CssBox"/> tree (<see cref="HtmlContainerInt.SetDeclarativeRoot"/>) - the declarative
        /// counterpart of <see cref="CascadeApplyStyles"/>, but far narrower: it does no defaulting/reset, no
        /// <see cref="StyleCarrier.InheritStyle"/> re-run, no user-agent-rule matching, no presentational-attribute
        /// translation, no inline-<c>style=""</c> phase (a declarative box never has one), no
        /// display-normalization (beyond settling <c>display: contents</c>, which needs the box tree
        /// <see cref="FlattenDisplayContents"/> splices), and no placeholder/first-line/first-letter/footnote/<c>@page</c> handling -
        /// every declaratively-built box already carries its own final, directly-assigned style, and this only
        /// layers a caller's own class/id/compound/descendant selector rules on top of it.
        /// <para>
        /// Precedence models a declarative <c>Layout.ContainerBuilder</c> call as equivalent to an
        /// inline <c>style=""</c> attribute: a matched non-<c>!important</c> declaration is skipped for any
        /// property name already in <see cref="CssBox.BuilderSetProperties"/> (see <see cref="AssignCssBlock"/>'s
        /// <c>skipPropertyNames</c>), but a matched <c>!important</c> declaration always applies - matching real
        /// CSS, where <c>!important</c> beats inline.
        /// </para>
        /// <para>
        /// A box flagged <see cref="CssBox.IsFragmentStyled"/> (the root, or any descendant, of an
        /// <c>IContainer.Html(...)</c>-spliced fragment - see <see cref="GenerateFragmentCssTree"/>) is skipped
        /// for matching, since it already went through a real, specificity-ordered HTML cascade of its own and
        /// re-matching a low-specificity document rule against it risks silently overriding a high-specificity
        /// fragment-internal one - but this still recurses into its children regardless of the flag, since a
        /// &lt;slot&gt; filled with ordinary declarative content (never itself flagged) must still participate
        /// normally.
        /// </para>
        /// </summary>
        internal static void ApplyDeclarativeStylesheet(CssBox root, CssData cssData, MediaQueryContext media, RenderContext renderContext, List<CssBox> displayContentsShells)
        {
            var valueParser = new CssValueParser(renderContext);
            ApplyDeclarativeStylesheetToBox(valueParser, root, cssData, media, displayContentsShells);
        }

        private static void ApplyDeclarativeStylesheetToBox(CssValueParser valueParser, CssBox box, CssData cssData, MediaQueryContext media, List<CssBox> displayContentsShells)
        {
            if (!box.IsFragmentStyled)
            {
                var (authorNormal, authorImportant) = cssData.GetAuthorStyleRulesForCascade(media, box);

                if (authorNormal.Count > 0 || authorImportant.Count > 0)
                {
                    var pendingVarProperties = new PendingVarMap();

                    var needsRevert = RulesUseRevertKeyword(authorNormal) || RulesUseRevertKeyword(authorImportant);
                    var priorSnapshot = needsRevert ? CssUtils.SnapshotProperties(box) : null;
                    var priorCustomSnapshot = needsRevert ? CssUtils.SnapshotCustomProperties(box) : null;
                    var captureLayerBands = cssData.HasCascadeLayers && RulesUseRevertLayerKeyword(authorNormal);

                    // Normal pass - skips any property name the declarative builder already set directly.
                    ApplyAuthorRulesInLayerBands(valueParser, box, authorNormal, importantPass: false,
                        priorSnapshot, priorCustomSnapshot, captureLayerBands, pendingVarProperties,
                        skipPropertyNames: box.BuilderSetProperties);

                    var afterNormalSnapshot = needsRevert ? CssUtils.SnapshotProperties(box) : priorSnapshot;
                    var afterNormalCustomSnapshot = needsRevert ? CssUtils.SnapshotCustomProperties(box) : priorCustomSnapshot;

                    // !important pass - never skips; always wins, even over a builder-set value.
                    ApplyAuthorRulesInLayerBands(valueParser, box, authorImportant, importantPass: true,
                        afterNormalSnapshot, afterNormalCustomSnapshot, captureLayerBands, pendingVarProperties,
                        skipPropertyNames: null);

                    ResolveDeferredVarProperties(valueParser, box, pendingVarProperties);
                    box.ResolveLogicalProperties();
                    CssUtils.ApplyCurrentColor(box, valueParser);
                }

                // A document stylesheet can hand a declaratively-built box display: contents too.
                ResolveDisplayContents(box, displayContentsShells);
            }

            foreach (var child in box.Boxes)
                ApplyDeclarativeStylesheetToBox(valueParser, child, cssData, media, displayContentsShells);
        }

        /// <summary>
        /// Merges a declarative page's own synthesized <c>@page</c> rules (<c>PageDescriptorBuilder.PageRules</c> - today, at most one base rule, built only by
        /// <c>Layout.IPageDescriptor.Header</c>/<c>Layout.IPageDescriptor.Footer</c> for their
        /// margin-box <c>content: element(...)</c> declarations) with a document-level stylesheet's own
        /// parsed <c>@page</c> rules (<c>Layout.IDocumentBuilder.Stylesheet</c>), for assignment to
        /// <see cref="HtmlContainerInt.PageRules"/>.
        /// <para>
        /// Naively concatenating the two lists is wrong: <see cref="Dom.PageRuleResolver"/> keeps only the
        /// LAST base-selector rule it sees for margin/size resolution, so if the stylesheet's own base rule
        /// sorted after the declarative one, the header/footer's margin-box content would be silently
        /// dropped entirely, not merged. This merges the two base rules into one instead (margin boxes
        /// merged per name, declarative wins a name both declare; page-level properties copied from the
        /// stylesheet's base rule except whichever margin/size property the caller marks explicit, so
        /// <c>PdfGenerator.AddDeclarativePage</c>'s own Track A geometry resolution is never
        /// silently re-overridden per-page by <see cref="Html.PageGeometryTable"/>'s separate
        /// per-page <see cref="Dom.PageRuleResolver"/> lookup). Named/pseudo-class stylesheet rules append
        /// as-is - there is no declarative equivalent to conflict with.
        /// </para>
        /// </summary>
        internal static IReadOnlyList<PageRule> BuildDeclarativePageRules(
            IReadOnlyList<PageRule> declarativeRules, CssData? stylesheetCssData,
            bool marginLeftIsExplicit, bool marginTopIsExplicit,
            bool marginRightIsExplicit, bool marginBottomIsExplicit, bool sizeIsExplicit)
        {
            if (stylesheetCssData is null)
                return declarativeRules;

            var stylesheetRules = stylesheetCssData.EnumerateRulesRecursive().OfType<PageRule>().ToList();
            if (stylesheetRules.Count == 0)
                return declarativeRules;

            var declarativeBase = declarativeRules.FirstOrDefault(r => r.Selector is null);
            var stylesheetBase = stylesheetRules.LastOrDefault(r => r.Selector is null);

            var result = new List<PageRule>();

            if (declarativeBase is null && stylesheetBase is not null)
            {
                var strippedBase = new PageRule(stylesheetBase.Parser);
                foreach (var margin in stylesheetBase.Margins)
                {
                    var copy = new MarginStyleRule(margin.Parser) { Selector = margin.Selector };
                    PageRuleResolver.MergeDeclarationsInto(copy.Style, margin.Style);
                    strippedBase.AppendChild(copy);
                }
                CopyPageStyleExceptExplicitGeometry(strippedBase.Style, stylesheetBase.Style,
                    marginLeftIsExplicit, marginTopIsExplicit, marginRightIsExplicit, marginBottomIsExplicit, sizeIsExplicit);
                result.Add(strippedBase);
            }
            else if (declarativeBase is not null && stylesheetBase is null)
            {
                result.Add(declarativeBase);
            }
            else if (declarativeBase is not null && stylesheetBase is not null)
            {
                var merged = new PageRule(declarativeBase.Parser);

                // Stylesheet's own margin boxes first (lower precedence), then the declarative
                // (Header/Footer-synthesized) ones layered on top - a name both declare resolves with the
                // declarative call winning, matching PageRuleResolver's own "later/more-specific wins"
                // per-name merge.
                var mergedMarginsByName = new Dictionary<string, MarginStyleRule>(StringComparer.OrdinalIgnoreCase);
                foreach (var margin in stylesheetBase.Margins.Concat(declarativeBase.Margins))
                {
                    var name = margin.Selector?.Text?.Trim().ToLowerInvariant();
                    if (string.IsNullOrEmpty(name)) continue;

                    if (!mergedMarginsByName.TryGetValue(name, out var mergedMargin))
                    {
                        mergedMargin = new MarginStyleRule(margin.Parser) { Selector = margin.Selector };
                        mergedMarginsByName[name] = mergedMargin;
                    }

                    PageRuleResolver.MergeDeclarationsInto(mergedMargin.Style, margin.Style);
                }

                foreach (var mergedMargin in mergedMarginsByName.Values)
                    merged.AppendChild(mergedMargin);

                CopyPageStyleExceptExplicitGeometry(merged.Style, stylesheetBase.Style,
                    marginLeftIsExplicit, marginTopIsExplicit, marginRightIsExplicit, marginBottomIsExplicit, sizeIsExplicit);

                result.Add(merged);
            }

            result.AddRange(stylesheetRules.Where(r => r.Selector is not null));
            return result;
        }

        /// <summary>
        /// Copies every declared page-level property from <paramref name="source"/> into
        /// <paramref name="target"/>, except a margin/size property the caller marks explicit (an edge or
        /// size the declarative page builder already set directly via <c>IPageDescriptor.Margin*</c>/
        /// <c>Size</c> - see <see cref="BuildDeclarativePageRules"/>) - simply never copying it, rather than
        /// copying then clearing, keeps a property the stylesheet never declared in the first place
        /// indistinguishable from one explicitly excluded here.
        /// </summary>
        private static void CopyPageStyleExceptExplicitGeometry(StyleDeclaration target, StyleDeclaration source,
            bool marginLeftIsExplicit, bool marginTopIsExplicit,
            bool marginRightIsExplicit, bool marginBottomIsExplicit, bool sizeIsExplicit)
        {
            foreach (var property in source.Declarations)
            {
                if (marginLeftIsExplicit && property.Name.Isi(PropertyNames.MarginLeft)) continue;
                if (marginTopIsExplicit && property.Name.Isi(PropertyNames.MarginTop)) continue;
                if (marginRightIsExplicit && property.Name.Isi(PropertyNames.MarginRight)) continue;
                if (marginBottomIsExplicit && property.Name.Isi(PropertyNames.MarginBottom)) continue;
                if (sizeIsExplicit && property.Name.Isi(PropertyNames.Size)) continue;
                target.SetProperty(property);
            }
        }

        /// <summary>
        /// Parses and cascades an HTML fragment for splicing into a declarative container
        /// (<c>Layout.ContainerBuilder.Html</c>)
        /// - the fragment-scoped counterpart of <see cref="GenerateCssTree"/>, reusing its own cascade/
        /// correction passes but skipping every whole-document-only concern: no <c>@page</c> handling (a
        /// fragment has no page of its own), no bidi-level assignment (the whole-tree
        /// <see cref="HtmlContainerInt.SetDeclarativeRoot"/> call already covers the fragment once it's
        /// spliced in, since splicing happens during tree-building, before that call runs - running it here
        /// too would be pure duplicated work with identical results), no table presentational-attribute/
        /// list-marker/first-letter/footnote whole-document bookkeeping beyond what each pass already does
        /// per-subtree, and no <c>&lt;link rel="stylesheet"&gt;</c> loading (see <see cref="CascadeParseStyles"/>'s
        /// own remarks - no <see cref="HtmlContainerInt"/> exists yet at fragment-splice time to resolve a
        /// network/relative URL through; a documented v1 limitation, not a bug to route around).
        /// </summary>
        /// <param name="html">the fragment markup to parse</param>
        /// <param name="renderContext">the platform adapter (for UA default styles, `&#64;font-face` registration, and value parsing)</param>
        /// <param name="cssData">
        /// The stylesheet to cascade the fragment against - typically the caller's own
        /// <c>PeachPdfCssContent</c> merged with UA defaults, already cloned by the caller so this
        /// method's own `&lt;style&gt;` tag collection (<see cref="CascadeParseStyles"/>) never mutates a
        /// shared instance.
        /// </param>
        /// <returns>
        /// The fragment's own synthetic root box (<see cref="HtmlParser.ParseDocument(string, CssBox?, bool)"/>'s
        /// default fresh <see cref="CssBox.CreateBlock()"/>) - never itself attached anywhere; the caller
        /// grafts its children onto the real tree (<see cref="CssBox.SetAllBoxes"/>) - together with the
        /// <c>display: contents</c> shells the fragment's own splice already removed from it, which no
        /// tree walk can find any more and the caller has to hand on to the container that will own the
        /// document (<see cref="HtmlContainerInt.DisplayContentsShells"/>).
        /// </returns>
        internal async ValueTask<(CssBox Root, List<CssBox> DisplayContentsShells)> GenerateFragmentCssTree(string html, RenderContext renderContext, CssData cssData)
        {
            var root = HtmlParser.ParseDocument(html);
            var cssValueParser = new CssValueParser(renderContext);

            // A shadow tree in the fragment is styled by its own sheets and the base ones, not by the fragment's.
            var scopeBaseData = cssData;
            var shadowRoots = ShadowTrees.Roots(root);

            (cssData, _) = await CascadeParseStyles(root, htmlContainer: null, cssData, cssDataChanged: false);
            foreach (var shadowRoot in shadowRoots)
                (shadowRoot.StyleData, _) = await CascadeParseStyles(shadowRoot.Root, htmlContainer: null, scopeBaseData, cssDataChanged: false);

            await CascadeApplyStyleFonts(cssData, renderContext);
            foreach (var shadowData in shadowRoots.Select(shadow => shadow.StyleData!).Where(data => !ReferenceEquals(data, scopeBaseData)).Distinct())
                await CascadeApplyStyleFonts(shadowData, renderContext);

            ShadowTrees.Flatten(root);

            // No page context exists at splice time, so there is no real viewport/page-box geometry to
            // evaluate @media width/height/orientation features against - the same "no HtmlContainerInt"
            // situation the standalone-SVG styling path is already in (MediaQueryContext.TypeOnly's own
            // doc comment). "print" matches the rest of the declarative pipeline's implicit target.
            var media = MediaQueryContext.TypeOnly("print");

            ResolveAutoDirectionality(root);

            var displayContentsShells = new List<CssBox>();
            CascadeApplyStyles(cssValueParser, root, cssData, media, displayContentsShells: displayContentsShells);

            EnsureListItemMarkers(cssValueParser, root, cssData, media);
            ApplyFirstLetterPseudoElements(cssValueParser, root, cssData, media);

            // No bidi pass runs here (see this method's remarks), so this is spliced against the
            // as-authored tree exactly as GenerateCssTree's own is, just without a bidi pass before it.
            FlattenDisplayContents(displayContentsShells, cssValueParser);

            SkipHiddenContents(root);

            WrapDetailsContents(root);
            CorrectTextBoxes(root);
            CorrectReplacedElementBoxes(root);
            CorrectLineBreaksBlocks(root);
            CorrectInlineBoxesParent(root);
            CorrectAbsolutelyPositionedInlineElements(root);
            CorrectBlockInsideInline(root);
            CorrectInlineBoxesParent(root);
            CollapseWhitespaceAcrossInlineBoundaries(root);
            CorrectAnonymousTables(root);

            return (root, displayContentsShells);
        }

        #region Private methods

        /// <summary>
        /// Registers every <c>@font-face</c> rule in <paramref name="cssData"/> with <paramref name="renderContext"/>.
        /// Purely <c>(cssData, adapter)</c>-scoped - no document/container dependency - so it is also reused by
        /// <see cref="HtmlContainerInt.SetDeclarativeRoot"/> to register fonts from a document-level stylesheet
        /// attached to a declarative document (<c>Layout.IDocumentBuilder.Stylesheet</c>).
        /// </summary>
        internal static async ValueTask CascadeApplyStyleFonts(CssData cssData, RenderContext renderContext, bool synchronousOnly = false, Uri? documentBaseUri = null)
        {
            // A sheet fetched from an address resolves its own relative references against that address; an inline <style> has none, so it
            // resolves against the document base (<base href>, else the host's base address), exactly as an <img src> does.
            var fallbackBaseUri = documentBaseUri ?? renderContext.BaseUri;

            // A render context that can fetch side by side (and keep what it fetched) is told the first web font of each face up front: the registration
            // below awaits them one at a time, and a page can declare dozens.
            if (!synchronousOnly && renderContext is IResourcePrefetcher prefetcher)
            {
                var addresses = new List<Uri>();
                foreach (var stylesheet in cssData.Stylesheets)
                {
                    foreach (var fontRule in cssData.FlattenRules(stylesheet.Rules).OfType<IFontFaceRule>())
                    {
                        if (CssValueParser.GetFontFacePropertyValue(fontRule.Source).FirstOrDefault(c => c.Url is not null)?.Url is not { } url)
                            continue;

                        try
                        {
                            // The same resolution registering the face does; one that is still relative is not loaded at all, so it is not fetched ahead either.
                            var sheetBase = stylesheet.BaseUri ?? fallbackBaseUri;
                            var address = sheetBase is not null ? new Uri(sheetBase, url) : new Uri(url, UriKind.RelativeOrAbsolute);
                            if (address.IsAbsoluteUri)
                                addresses.Add(address);
                        }
                        catch (UriFormatException)
                        {
                            // Not an address; registering the face reports what is wrong.
                        }
                    }
                }

                if (addresses.Count > 1)
                    await prefetcher.PrefetchAsync(addresses);
            }

            foreach (var stylesheet in cssData.Stylesheets)
            {
                // Descend into @layer/@media/@supports/@container so an @font-face nested in a layer is
                // still collected; per-stylesheet so each rule's src url() still resolves against this
                // sheet's own BaseUri.
                foreach (var fontRule in cssData.FlattenRules(stylesheet.Rules).OfType<IFontFaceRule>())
                {
                    var fontFamilyName = CssValueParser.GetFontFaceFamilyName(fontRule.Family);
                    var fontFaceCandidates = CssValueParser.GetFontFacePropertyValue(fontRule.Source);

                    // The @font-face rule's own font-weight/font-style/font-stretch descriptors are
                    // authoritative for how THIS specific resource participates in matching, independent
                    // of what the file's own internal tables say - resolve them once per rule and apply
                    // to every src candidate it declares.
                    var descriptors = FontFaceDescriptorResolver.Resolve(fontRule.Weight, fontRule.Style, fontRule.Stretch);

                    // The unicode-range descriptor restricts which codepoints this face is used for; null
                    // (absent/unparseable) means "use it for whatever the font's cmap covers".
                    var unicodeRanges = UnicodeRangeParser.Parse(fontRule.Range);

                    // src is itself a comma-separated fallback list (e.g. woff2, then woff, then a local()
                    // match) - try each candidate in declaration order, local() before url() within a
                    // candidate exactly as before, and stop at the first one that actually loads.
                    foreach (var fontFaceDefinition in fontFaceCandidates)
                    {
                        var isLoaded = false;

                        if (fontFaceDefinition.Local is not null)
                        {
                            isLoaded = await AsyncGuard.Require(renderContext.AddLocalFontFamily(fontFamilyName, fontFaceDefinition.Local, descriptors, unicodeRanges), synchronousOnly, "load the local font", fontFaceDefinition.Local);
                        }

                        if (!isLoaded && fontFaceDefinition.Url is not null)
                        {
                            try
                            {
                                isLoaded = await AsyncGuard.Require(renderContext.AddFontFamilyFromUrl(fontFamilyName, fontFaceDefinition.Url, fontFaceDefinition.Format, stylesheet.BaseUri ?? fallbackBaseUri, descriptors, unicodeRanges), synchronousOnly, "load the web font", fontFaceDefinition.Url);
                            }
                            catch (PeachDrawing.Text.TypefaceFormatException)
                            {
                                // Data that is not a font is a source that failed to load: the next one is tried (CSS Fonts 4, "font-face-src").
                                isLoaded = false;
                            }
                        }

                        if (isLoaded) break;
                    }
                }
            }
        }

        /// <summary>
        /// Tells a render context that can fetch side by side (<see cref="IResourcePrefetcher"/>) which style sheets the document links, so they are all fetched at once:
        /// <see cref="CascadeParseStyles"/> loads them one at a time, in document order, and each wait adds to the load. The parse still runs in order.
        /// </summary>
        private static async ValueTask PrefetchStylesheetsAsync(CssBox root, HtmlContainerInt htmlContainer)
        {
            if (htmlContainer.SynchronousOnly || htmlContainer.RenderContext is not IResourcePrefetcher prefetcher)
                return;

            var addresses = new List<Uri>();
            CollectStylesheetAddresses(root, htmlContainer, addresses);
            if (addresses.Count > 1)
                await prefetcher.PrefetchAsync(addresses);
        }

        private static void CollectStylesheetAddresses(CssBox box, HtmlContainerInt htmlContainer, List<Uri> addresses)
        {
            if (box.HtmlTag is { } tag && tag.Name.Equals("link", StringComparison.OrdinalIgnoreCase)
                && box.GetAttribute("rel", string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                    .Any(token => token.Equals("stylesheet", StringComparison.OrdinalIgnoreCase))
                && box.GetAttribute("href", string.Empty) is { Length: > 0 } href)
            {
                try
                {
                    if (CommonUtils.ResolveAgainstDocumentBase(htmlContainer, href) is { } address)
                        addresses.Add(address);
                }
                catch (Exception e) when (e is UriFormatException or ArgumentException)
                {
                    // Not an address; loading the style sheet later reports what is wrong.
                }
            }

            foreach (var child in box.Boxes)
                CollectStylesheetAddresses(child, htmlContainer, addresses);
        }

        // The policy the document's <meta http-equiv="Content-Security-Policy"> elements set, or null when there are none.
        private static Utils.ContentSecurityPolicy? FindContentSecurityPolicy(CssBox root)
        {
            Utils.ContentSecurityPolicy? policy = null;
            void Walk(CssBox box)
            {
                if (box.HtmlTag is { } tag && tag.Name.Equals("meta", StringComparison.OrdinalIgnoreCase)
                    && tag.TryGetAttribute("http-equiv") is { } equiv && equiv.Trim().Equals("content-security-policy", StringComparison.OrdinalIgnoreCase)
                    && tag.TryGetAttribute("content") is { } content)
                {
                    policy ??= new Utils.ContentSecurityPolicy();
                    policy.Add(content);
                }

                foreach (var child in box.Boxes)
                    Walk(child);
            }

            Walk(root);
            return policy;
        }

        /// <summary>
        /// Read styles defined inside the dom structure in links and style elements.<br/>
        /// If the html tag is "style" tag parse it content and add to the css data for all future tags parsing.<br/>
        /// If the html tag is "link" that point to style data parse it content and add to the css data for all future tags parsing.<br/>
        /// </summary>
        /// <param name="box">the box to parse style data in</param>
        /// <param name="htmlContainer">
        /// the html container to use for reference resolve, or <see langword="null"/> when parsing an
        /// <c>IContainer.Html(...)</c>-spliced fragment (<see cref="GenerateFragmentCssTree"/>), which has no
        /// container yet to resolve a <c>&lt;link&gt;</c>'s network/relative URL through - a
        /// <c>&lt;link rel=stylesheet&gt;</c> is silently skipped in that case (documented v1 limitation); a
        /// fragment's own <c>&lt;style&gt;</c> tag is unaffected, since it never needs <paramref name="htmlContainer"/>.
        /// </param>
        /// <param name="cssData">the style data to fill with found styles</param>
        /// <param name="cssDataChanged">check if the css data has been modified by the handled html not to change the base css data</param>
        private async ValueTask<(CssData cssData, bool cssDataChanged)> CascadeParseStyles(CssBox box, HtmlContainerInt? htmlContainer, CssData cssData, bool cssDataChanged)
        {
            if (box.HtmlTag != null)
            {
                // Check for the <link rel=stylesheet> tag. Per HTML4/5, `rel` is a space-separated set
                // of link types (e.g. `rel="appendix stylesheet"` is still a stylesheet link), so this
                // must check for the "stylesheet" token rather than requiring an exact match.
                if (htmlContainer is not null &&
                   box.HtmlTag.Name.Equals("link", StringComparison.OrdinalIgnoreCase) &&
                   box.GetAttribute("rel", string.Empty)
                       .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                       .Any(token => token.Equals("stylesheet", StringComparison.OrdinalIgnoreCase)))
                {
                    CloneCssData(ref cssData, ref cssDataChanged);
                    var (stylesheet, resolvedUri) = await StylesheetLoadHandler.LoadStylesheet(htmlContainer, box.GetAttribute("href", string.Empty));
                    if (stylesheet != null)
                        await _cssParser.ParseStyleSheet(cssData, stylesheet, resolvedUri);
                }

                // Check for the <style> tag
                if (box.HtmlTag.Name.Equals("style", StringComparison.OrdinalIgnoreCase) && box.Boxes.Count > 0)
                {
                    CloneCssData(ref cssData, ref cssDataChanged);
                    // The tokenizer splits a <style> element's raw text into multiple data tokens whenever the
                    // CSS contains a '<' (e.g. an @property `syntax: "<color>"` descriptor, or content: "<"),
                    // producing several child text boxes. They are one stylesheet and must be concatenated
                    // before parsing — parsing each fragment separately splits declarations mid-value.
                    var styleText = box.HtmlTag.Node?.SheetOverrideText ?? string.Concat(box.Boxes.Select(child => child.Text));
                    if (htmlContainer?.StylePolicy is not { } policy || policy.AllowsStyleElement(styleText, box.HtmlTag.TryGetAttribute("nonce")))
                        await _cssParser.ParseStyleSheet(cssData, styleText);
                }
            }

            foreach (var childBox in box.Boxes)
            {
                (cssData, cssDataChanged) = await CascadeParseStyles(childBox, htmlContainer, cssData, cssDataChanged);
            }

            return (cssData, cssDataChanged);
        }

        /// <param name="htmlContainer">the container whose page geometry a base <c>@page</c> rule may adjust</param>
        /// <param name="root">the document/declarative tree root, for em/rem font-size resolution</param>
        /// <param name="cssData">the stylesheet to read base <c>@page</c> rules from</param>
        /// <param name="allowMarginLeft">
        /// Whether a base rule's <c>margin-left</c> may overwrite <paramref name="htmlContainer"/>'s current
        /// value - false when the declarative document-building API's own <c>IPageDescriptor.MarginLeft</c>
        /// call already set it explicitly (see <c>PdfGenerator.AddDeclarativePage</c>), so an
        /// explicit builder call always outranks a document-level stylesheet's base <c>@page</c> rule, the
        /// same precedence <see cref="ApplyDeclarativeStylesheet"/> gives an ordinary property. True (every
        /// declared value applies) for the ordinary whole-document HTML path, which has no such override to
        /// protect.
        /// </param>
        /// <param name="allowMarginTop">Same as <paramref name="allowMarginLeft"/>, for <c>margin-top</c>.</param>
        /// <param name="allowMarginRight">Same as <paramref name="allowMarginLeft"/>, for <c>margin-right</c>.</param>
        /// <param name="allowMarginBottom">Same as <paramref name="allowMarginLeft"/>, for <c>margin-bottom</c>.</param>
        /// <param name="allowSize">Same as <paramref name="allowMarginLeft"/>, for <c>size</c>.</param>
        /// <param name="rootFontPt">
        /// The real <c>&lt;html&gt;</c> element's font size, once the cascade has resolved it, used as the
        /// <c>em</c>/<c>rem</c> basis; null (the pre-cascade pass) reads the synthetic root's default font.
        /// </param>
        internal static void CascadeApplyPageStyles(HtmlContainerInt htmlContainer, CssBox root, CssData cssData,
            bool allowMarginLeft = true, bool allowMarginTop = true,
            bool allowMarginRight = true, bool allowMarginBottom = true, bool allowSize = true,
            double? rootFontPt = null)
        {
            // HtmlContainerInt.MarginTop/Bottom/Left/Right live in the same "internal pixel space" as
            // every other layout coordinate (PageSize, Location, box positions) - under ShrinkToFit/
            // ScaleToPageSize (or a non-72 PixelsPerInch), that space is the CSS-point value scaled by
            // PixelsPerPoint, not the raw point value itself (see HtmlContainer.MarginTop's public
            // setter: `HtmlContainerInt.MarginTop = value * PixelsPerPoint`, and PdfGenerator.SetContent,
            // which combines these margins with PageSize entirely through that public, PixelsPerPoint-
            // aware wrapper). CssValueParser.ParseLength's mm/cm/in/pt/pc branches resolve straight to
            // points, deliberately unscaled (see Length.ToPixels's own doc comment) - so a raw assignment
            // here bypassed the scaling every other margin-setting path applies, leaving a real,
            // PixelsPerPoint-sized discrepancy between this container's own notion of its page-content
            // band height and the actual physical per-page PDF clip (PdfGenerator.AddPdfPages, resolved
            // independently via DomParser.ParseLengthToPdfPoints, which is correctly always in true
            // points since it feeds an Rect directly). PixelsPerPoint is usually 1.0 (so this was
            // invisible) but ShrinkToFit/ScaleToPageSize commonly nudge it away from 1.0 by even a
            // fraction of a percent for perfectly ordinary content - enough for a box relocated to
            // "the next page's content top" by layout's own (slightly wrong) accounting to land a hair
            // inside the previous page's true physical clip window, emitting a clipped-but-present
            // duplicate text run into that page's content stream (see MarginBoxRenderer.cs's own
            // PixelsPerPoint reconciliation for the identical, already-established pattern/precedent).
            var pixelsPerPoint = htmlContainer.RenderContext?.LayoutUnitsPerPoint ?? 1.0;

            ApplyPageStylesOnce(htmlContainer, root, cssData, pixelsPerPoint,
                allowMarginLeft, allowMarginTop, allowMarginRight, allowMarginBottom, allowSize, rootFontPt);

            // Issue #582 / "Direction 1": this method runs before CascadeApplyStyles and every box-tree
            // correction pass in GenerateCssTree - none of that expensive work has started yet - so if
            // the document's own base @page { size } rule differs from the page size ApplyPageStylesOnce
            // just resolved margins/PageLengthContext against, correct htmlContainer.PageSize and resolve
            // once more IN PLACE, instead of the old behavior (PdfGenerator.AddPdfPages discarding this
            // whole parse pass and calling SetHtml a second time - a full HTML re-parse + CSS re-cascade +
            // every correction pass, just to fix up a page-width-dependent margin). This preserves
            // css-page-3 §7.1: a percentage/em @page margin must resolve against the true page-box width,
            // which is only known once CssPageSize itself has been resolved.
            //
            // At most one retry, and it is safe: ParsePageSizeToPdfPoints (below) resolves CssPageSize
            // using only context.EmPt/RemPt (the root/page font basis), never context.HundredPercentPt
            // (the width basis) - so CssPageSize's own value does NOT depend on htmlContainer.PageSize and
            // resolves to the identical value on the second call. Only the margins - which DO read
            // HundredPercentPt for `%` - actually change between the two calls, becoming correct.
            //
            // PeachBrackets.Utilities.Utils.Convert(htmlContainer.PageSize, pixelsPerPoint) reconstructs the
            // caller-configured page size (an Size, true points) from PageSize (an Size,
            // PixelsPerPoint-scaled internal pixel space, per HtmlContainerInt.PageSize's own doc
            // comment) - nothing between PdfGenerator.SetContent assigning it and this point mutates it,
            // so this is the same comparison PdfGenerator.AddPdfPages used to make one layer up, just
            // before the expensive work starts instead of after. Fully qualified: this namespace
            // (PeachBrackets.Html.Parse) nests under PeachBrackets.Html, whose sibling PeachBrackets.Html.
            // Utils namespace would otherwise shadow the unqualified "Utils" name ahead of the `using
            // PeachBrackets.Utilities;` import.
            if (htmlContainer.CssPageSize is { } cssPageSize &&
                cssPageSize != PeachBrackets.Utilities.Utils.ToPoints(htmlContainer.PageSize, pixelsPerPoint))
            {
                htmlContainer.PageSize = PeachBrackets.Utilities.Utils.ToPixels(cssPageSize, pixelsPerPoint);
                ApplyPageStylesOnce(htmlContainer, root, cssData, pixelsPerPoint,
                    allowMarginLeft, allowMarginTop, allowMarginRight, allowMarginBottom, allowSize, rootFontPt);
            }
        }

        private static void ApplyPageStylesOnce(HtmlContainerInt htmlContainer, CssBox root, CssData cssData, double pixelsPerPoint,
            bool allowMarginLeft = true, bool allowMarginTop = true,
            bool allowMarginRight = true, bool allowMarginBottom = true, bool allowSize = true,
            double? rootFontPt = null)
        {
            // ParseLength's absolute-unit branches (pt/mm/cm/in/pc, and px at the spec-correct
            // 1px = 0.75pt via Length.PointsPerPx) resolve straight to raw, unscaled points - for
            // those, multiplying by pixelsPerPoint once at the end (below) is exactly the scaling
            // needed. But its percentage/em/rem branches resolve against
            // hundredPercent/emFactor/remFactor - here, htmlContainer.PageSize.Width (internal
            // pixel space, i.e. true points already multiplied by PixelsPerPoint - see
            // CascadeApplyPageStyles's own doc comment) and root.GetEmHeight()/GetRemHeight() (the
            // adapter's device-scaled font-measurement space, i.e. true points already DIVIDED by
            // PixelsPerPoint - CreateFontInt's own doc comment, and DerivedStyle.ActualFont's) - these
            // two scale in OPPOSITE directions relative to PixelsPerPoint, so each needs its own
            // correction to reach true-point space: PageSize.Width is divided, GetEmHeight()/
            // GetRemHeight() are multiplied (issue #631 - the previous code divided both, which left
            // the em/rem basis wrong by PixelsPerPoint² once the final multiply below re-applied the
            // scaling). Normalizing all three bases to true-point space first, so ParseLength's result
            // is uniformly in true points regardless of which unit branch it took, then scaling that
            // single result by pixelsPerPoint once, keeps every unit type correct.
            // The same true-point bases the base rule resolves relative units against, captured as
            // this parse pass's shared snapshot so per-page rules (resolved later, at band-geometry/
            // paint time via PageRuleResolver.ResolvePageMargins) see identical numbers - SetContent
            // reassigns PageSize after SetHtml, so recomputing these bases later would break
            // base-vs-per-page identity for percentage margins. Captured unconditionally (not only
            // when a base rule exists): per-page rules can appear without one.
            // The em/ex basis is the base @page context's own font-size when a base @page rule sets one
            // (css-page-3 §7.1 / issue #162), falling back to the root element's font otherwise — preserving
            // the documented root-based convention for the common case where no @page { font-size } exists.
            // rem stays root-based. The base font-size is the last non-empty one declared on a base @page rule
            // (document order = cascade order for equal specificity).
            var basePageFontSize = cssData.EnumerateRulesRecursive().OfType<PageRule>()
                .Where(r => r.Selector == null)
                .Select(r => r.Style?.FontSize)
                .LastOrDefault(fs => !string.IsNullOrEmpty(fs));
            var emPt = string.IsNullOrEmpty(basePageFontSize)
                ? rootFontPt ?? root.GetEmHeight()
                : MarginBoxRenderer.ResolveFontSizePt(basePageFontSize);

            // A page scale (HtmlDocumentOptions.PageScale) makes the sheet that many times larger; what an @page rule declares is multiplied by it
            // (below), so a percentage is measured against the sheet as it would be unscaled and scaled with the rest.
            var pageScale = htmlContainer.PageScale;
            var lengthContext = new PageLengthContext(
                emPt,
                rootFontPt ?? root.GetRemHeight(),
                htmlContainer.PageSize.Width / pixelsPerPoint / pageScale,
                htmlContainer.PageSize.Height / pixelsPerPoint / pageScale);
            htmlContainer.PageLengthContext = lengthContext;

            // Resolve through the same null-aware overload the per-page path uses (see
            // PageRuleResolver.ResolvePageMargins), so a base-rule margin in a unit with no page
            // context (vw/vh/vmin/vmax/ch) or an otherwise-unparseable value yields null and the
            // assignment below is skipped - leaving the PdfGenerateConfig-configured/UA-default
            // margin in place, per CSS Syntax error handling (an invalid declaration is dropped,
            // not silently resolved to zero). All previously-supported units (absolute, em/rem/ex/%,
            // calc()) still resolve identically. The once-only PixelsPerPoint scaling is preserved.
            double? ParseMarginLength(string value, bool vertical = false)
            {
                var pt = ParseLengthToPdfPoints(value, vertical ? lengthContext.ForVertical() : lengthContext);
                return pt.HasValue ? pt.Value * pixelsPerPoint * pageScale : null;
            }

            // Descend into @layer/@media/@supports/@container so a base @page nested in a layer applies.
            foreach (var pageRule in cssData.EnumerateRulesRecursive().OfType<PageRule>())
            {
                // Only base @page rules (no selector) affect global margins and size
                if (pageRule.Selector != null)
                    continue;

                if (allowMarginLeft && pageRule.Style.MarginLeft.Length > 0 && ParseMarginLength(pageRule.Style.MarginLeft) is { } left)
                {
                    htmlContainer.MarginLeft = left;
                }

                if (allowMarginTop && pageRule.Style.MarginTop.Length > 0 && ParseMarginLength(pageRule.Style.MarginTop, vertical: true) is { } top)
                {
                    htmlContainer.MarginTop = top;
                }

                if (allowMarginBottom && pageRule.Style.MarginBottom.Length > 0 && ParseMarginLength(pageRule.Style.MarginBottom, vertical: true) is { } bottom)
                {
                    htmlContainer.MarginBottom = bottom;
                }

                if (allowMarginRight && pageRule.Style.MarginRight.Length > 0 && ParseMarginLength(pageRule.Style.MarginRight) is { } right)
                {
                    htmlContainer.MarginRight = right;
                }

                if (allowSize && pageRule.Style.Size.Length > 0)
                {
                    // CssPageSize is documented/consumed as true PDF points (PdfGenerator.AddPdfPages
                    // assigns it straight to orgPageSize), not internal pixel space - unlike the
                    // margins above, this one deliberately stays unscaled. The base rule's own
                    // "otherwise-configured size" (for a bare orientation keyword to rotate) is the
                    // caller-configured PdfGenerateConfig size, reconstructed the same way the retry
                    // check above does.
                    var baseSizePt = PeachBrackets.Utilities.Utils.ToPoints(htmlContainer.PageSize, pixelsPerPoint);
                    var unscaledBase = new Size(baseSizePt.Width / pageScale, baseSizePt.Height / pageScale);
                    htmlContainer.CssPageSize = ParsePageSizeToPdfPoints(pageRule.Style.Size, lengthContext, unscaledBase) is { } declared
                        ? new Size(declared.Width * pageScale, declared.Height * pageScale)
                        : null;
                }
            }
        }

        private static readonly FrozenDictionary<string, Size> NamedPageSizes = new Dictionary<string, Size>(StringComparer.OrdinalIgnoreCase)
        {
            { "a0",      new Size(2383.94, 3370.39) },
            { "a1",      new Size(1683.78, 2383.94) },
            { "a2",      new Size(1190.55, 1683.78) },
            { "a3",      new Size(841.89,  1190.55) },
            { "a4",      new Size(595.28,   841.89) },
            { "a5",      new Size(419.53,   595.28) },
            { "a6",      new Size(297.64,   419.53) },
            { "b4",      new Size(708.66,  1000.63) },
            { "b5",      new Size(498.90,   708.66) },
            { "letter",  new Size(612,       792)   },
            { "legal",   new Size(612,      1008)   },
            { "ledger",  new Size(1224,      792)   },
            { "tabloid", new Size(792,      1224)   },
        }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Resolves an <c>@page { size: ... }</c> value to true PDF points, for the winning rule of
        /// ANY selector kind (base, <c>:first</c>/<c>:left</c>/<c>:right</c>, or named) -
        /// <paramref name="baseSizePt"/> is whichever size this rule would otherwise fall back to (the
        /// document's configured/base size for a base rule; a named/pseudo rule's own base-rule
        /// fallback via <see cref="Dom.PageRuleResolver.ResolvePageSize"/>), used both as the "no size
        /// declared" fallback and as the size a bare orientation keyword rotates.
        /// </summary>
        internal static Size? ParsePageSizeToPdfPoints(string sizeValue, PageLengthContext context, Size baseSizePt)
        {
            var parts = sizeValue.Trim().Split(Array.Empty<char>(), StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0)
                return null;

            // Classify every token in one pass. Per css-page-3 §7.1 the grammar is
            // <length>{1,2} | auto | [ <page-size> || [ portrait | landscape ] ]; a value that does
            // not match it is invalid as a whole and must be dropped (CSS Syntax §9), not partially
            // honored - so any token that is present but not a valid component invalidates the whole
            // declaration (issue #163), rather than being silently skipped.
            Size? namedSize = null;
            bool? landscape = null;
            double? firstLength = null, secondLength = null;
            var invalid = false;

            foreach (var part in parts)
            {
                if (part.Equals("portrait", StringComparison.OrdinalIgnoreCase))
                {
                    if (landscape.HasValue) invalid = true;
                    landscape = false;
                }
                else if (part.Equals("landscape", StringComparison.OrdinalIgnoreCase))
                {
                    if (landscape.HasValue) invalid = true;
                    landscape = true;
                }
                else if (NamedPageSizes.TryGetValue(part, out var known))
                {
                    if (namedSize.HasValue) invalid = true;
                    namedSize = known;
                }
                else
                {
                    // "size: 0" parses as a length (the shared grammar accepts unitless zero), but a
                    // degenerate zero/negative page dimension is rejected as it always was - and now
                    // rejects the whole declaration rather than squaring the other dimension. A token
                    // that isn't a <length> at all (%/vw/ch/garbage) returns null here → also invalid.
                    var pt = ParseSizeDimensionToPdfPoints(part, context);
                    if (pt is not > 0) invalid = true;
                    else if (firstLength == null) firstLength = pt;
                    else if (secondLength == null) secondLength = pt;
                    else invalid = true; // more than two lengths
                }
            }

            // A length can't combine with a named size or an orientation keyword (the <length>{1,2}
            // branch is mutually exclusive with the [ <page-size> || orientation ] branch).
            if (firstLength.HasValue && (namedSize.HasValue || landscape.HasValue))
                invalid = true;

            if (invalid)
                return null;

            if (namedSize.HasValue)
            {
                var size = namedSize.Value;
                if (landscape == true && size.Width < size.Height)
                    size = new Size(size.Height, size.Width);
                else if (landscape == false && size.Width > size.Height)
                    size = new Size(size.Height, size.Width);
                return size;
            }

            if (firstLength.HasValue)
                return new Size(firstLength.Value, secondLength ?? firstLength.Value);

            if (landscape.HasValue)
            {
                // An orientation keyword alone (no <page-size>): css-page-3 §7.1 only defines this as
                // "the size of the page sheet is chosen by the UA" - it does not itself mandate rotating
                // an otherwise-configured size, but doing so is a common, defensible UA choice (Prince/
                // WeasyPrint-style) and is what this codebase's own docs already (and, until this fix,
                // incorrectly) claimed. Rotate baseSizePt only when the keyword's implied orientation
                // actually differs from its current one - `landscape` on an already-landscape size is a
                // no-op, not a second rotation. This also keeps CascadeApplyPageStyles's own two-pass
                // retry idempotent: the retry re-enters with PageSize already rotated, so the second call
                // correctly does nothing.
                var size = baseSizePt;
                if (landscape.Value && size.Width < size.Height)
                    size = new Size(size.Height, size.Width);
                else if (!landscape.Value && size.Width > size.Height)
                    size = new Size(size.Height, size.Width);
                return size;
            }

            // `auto` and any other unrecognized single token fall into the invalid branch above and
            // return null here too - "keep whatever this rule would otherwise fall back to".
            return null;
        }

        /// <summary>
        /// Resolves a single <c>@page { size: ... }</c> dimension to true PDF points. Per
        /// <see href="https://www.w3.org/TR/css-page-3/#page-size-prop">css-page-3 §7.1</see> the
        /// grammar is <c>&lt;length&gt;{1,2}</c>: absolute units resolve context-free, and the
        /// font-relative <c>em</c>/<c>ex</c>/<c>ch</c>/<c>rem</c> resolve against the root element's font -
        /// the same basis <c>@page</c> margins use (the page context's font in the common case where
        /// no <c>@page { font-size }</c> is set; <c>ch</c> approximates <c>0.5em</c> - see
        /// <see cref="Length.ToPixels"/> - so it needs no basis beyond the same em). Percentages are not a
        /// <c>&lt;length&gt;</c> for <c>size</c> (sheet geometry is document-global, not relative to any
        /// box), and viewport units have no page-sheet basis (a page rule defining its own geometry in
        /// terms of the viewport is self-referential) - both return null so the declaration is ignored
        /// and the configured page size is kept.
        /// </summary>
        private static double? ParseSizeDimensionToPdfPoints(string value, PageLengthContext context)
        {
            var absolute = ParseLengthToPdfPoints(value);
            if (absolute.HasValue)
                return absolute;

            if (!Length.TryParse(value.Trim().ToLowerInvariant(), out var length))
                return null;

            return length.IsFontRelative
                ? length.ToPixels(context.EmPt, context.RemPt, context.HundredPercentPt)
                : null;
        }

        internal static double? ParseLengthToPdfPoints(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return null;

            // Tokenization, unit classification, AND numeric conversion are all delegated to the
            // CSS-OM Length struct rather than re-implemented here, so both layers agree on the
            // length grammar and on every unit's conversion — including spec-correct CSS px
            // (1px = 1/96in = 0.75pt via Length.PointsPerPx) and that a unitless value is only
            // valid when it is zero, which is exactly how the CSS-OM serializes every zero length
            // (Length.ToString() drops the unit). Units are ASCII case-insensitive per CSS Syntax;
            // Length.GetUnit matches lowercase.
            if (!Length.TryParse(value.Trim().ToLowerInvariant(), out var length) || !length.IsAbsolute)
                return null; // relative units (em/rem/%/...) have no resolution context at this layer

            return length.ToPixels(0, 0, 0);
        }

        /// <summary>
        /// Like <see cref="ParseLengthToPdfPoints(string)"/>, but with the captured per-pass
        /// <see cref="PageLengthContext"/> so relative units (em/rem/ex/ch/%) and calc() expressions
        /// resolve too - against the exact same bases the base <c>@page</c> rule used, so a
        /// textually identical margin resolves identically in a base rule and a per-page rule.
        /// Returns null (caller falls back to the base margin) for viewport units - which have no
        /// meaningful page context here (a page rule defining its own geometry in terms of the viewport
        /// is self-referential) - rather than letting <see cref="Length.ToPixels"/> silently zero them
        /// into surprise zero-margins, and for unparseable input. <c>ch</c> is not excluded: it
        /// approximates <c>0.5em</c> (see <see cref="Length.ToPixels"/>), which needs no basis beyond the
        /// same <c>EmPt</c> already captured here for <c>em</c> itself.
        /// </summary>
        internal static double? ParseLengthToPdfPoints(string value, PageLengthContext context)
        {
            if (string.IsNullOrWhiteSpace(value))
                return null;

            var normalized = value.Trim().ToLowerInvariant();

            if (CssValueParser.IsCalcFunction(normalized))
            {
                // Same shared CalcParser/CalcEvaluator path the base rule takes through ParseLength,
                // with the same true-point bases - base and per-page calc() agree by construction.
                return CssValueParser.ParseLength(
                    normalized, context.HundredPercentPt, context.EmPt, context.RemPt, null, false);
            }

            if (!Length.TryParse(normalized, out var length))
                return null;

            return length.Type is Length.Unit.Vw or Length.Unit.Vh or Length.Unit.Vi or Length.Unit.Vb or
                Length.Unit.Vmin or Length.Unit.Vmax or
                Length.Unit.Svw or Length.Unit.Svh or Length.Unit.Svi or Length.Unit.Svb or
                Length.Unit.Svmin or Length.Unit.Svmax or
                Length.Unit.Lvw or Length.Unit.Lvh or Length.Unit.Lvi or Length.Unit.Lvb or
                Length.Unit.Lvmin or Length.Unit.Lvmax or
                Length.Unit.Dvw or Length.Unit.Dvh or Length.Unit.Dvi or Length.Unit.Dvb or
                Length.Unit.Dvmin or Length.Unit.Dvmax
                ? null
                : length.ToPixels(context.EmPt, context.RemPt, context.HundredPercentPt);
        }

        /// <summary>
        /// Self-check for the inherited-only style cache, for tests: while a counter is set, a cache hit runs the cascade anyway,
        /// throws if the style it makes is not the cached one, and counts the hit.
        /// </summary>
        internal static readonly System.Threading.AsyncLocal<SharedStyleCheck?> VerifySharedStyles = new();

        /// <summary>Whether the cascade of a document takes the style of its elements' boxes from the element cascade (see <see cref="ElementCascade"/>); null for the default, <see cref="ElementCascadeByDefault"/>. For tests.</summary>
        internal static readonly System.Threading.AsyncLocal<bool?> UseElementCascade = new();

        /// <summary>The default of <see cref="UseElementCascade"/>: on, unless the environment says <c>PEACH_ELEMENT_CASCADE=0</c> (to compare with the box cascade).</summary>
        /// <summary>Attribute changes the elements are matched under besides the host's, for the cascade in progress (see <c>RecascadeForState</c>).</summary>
        private static readonly System.Threading.AsyncLocal<IReadOnlyDictionary<PeachBrackets.Dom.Element, Dictionary<string, string?>>?> ExtraMatchingOverrides = new();

        // The host's attribute changes with the ones a cascade in progress is run under, as the one map matching and the tags read.
        private static IReadOnlyDictionary<PeachBrackets.Dom.Element, Dictionary<string, string?>>? MatchingOverridesOf(HtmlContainerInt container)
        {
            var host = container.AttributeOverrides;
            var extra = ExtraMatchingOverrides.Value;
            if (extra is not { Count: > 0 })
                return host;

            var merged = new Dictionary<PeachBrackets.Dom.Element, Dictionary<string, string?>>();
            if (host is not null)
            {
                foreach (var (element, changes) in host)
                    merged[element] = new Dictionary<string, string?>(changes);
            }

            foreach (var (element, changes) in extra)
            {
                if (!merged.TryGetValue(element, out var into))
                    merged[element] = into = [];

                foreach (var (name, value) in changes)
                    into[name] = value;
            }

            return merged;
        }

        internal static readonly bool ElementCascadeByDefault = Environment.GetEnvironmentVariable("PEACH_ELEMENT_CASCADE") != "0";

        /// <summary>The element cascade the walk of the box cascade in progress takes styles from; null when it makes them itself.</summary>
        private static readonly System.Threading.AsyncLocal<ElementCascade?> ActiveElementCascade = new();

        // Gives the box of an element the style its element computed to (before box generation adjusts it) and what making that style found out: the pseudo-elements the element has, the
        // interaction state some rule it could match reads, and whether a declaration read its place among its siblings.
        private static void AdoptElementStyle(CssValueParser valueParser, CssBox box, ElementCascade cascade, PeachBrackets.Dom.Element element)
        {
            var style = cascade.CascadedStyleOf(element);
            box.AdoptComputedStyle(style);
            box.AdoptLogicalState(cascade.BuilderOf(element));
            (box.LineHeightDeclared, box.FontSizeDeclared, box.MathDepthDeclared) = cascade.DeclaredOf(element);
            RecordElementStyle(box, style);
            box.UsesSiblingPosition = cascade.UsesSiblingPositionOf(element);
            if (element.HasStatefulCandidates)
                box.CopyStatefulCandidatesFrom(true, element.HasRelationalStatefulCandidates);

            if (element.PseudoElements is { } pseudoElements)
            {
                foreach (var pseudo in pseudoElements)
                    CssData.CreatePseudoElementBox(box, pseudo.Name, pseudo);
            }
        }

        // Gives the box of a pseudo-element the style its virtual child computes to (see ElementCascade.StyleOfPseudo) and what making it found out, as AdoptElementStyle does for an element's.
        private static void AdoptPseudoElementStyle(CssBox box, ElementCascade cascade)
        {
            var source = box.PseudoSource!;
            var element = source.Originating;

            // What it inherits from: the element its box is a child of, which is its originating element but for a ::first-letter split off the text of a descendant.
            StyleBuilder? inheritFrom = null;
            for (var ancestor = box.ParentBox; ancestor is not null; ancestor = ancestor.ParentBox)
            {
                if (ancestor.HtmlTag?.Node is not { } parentElement)
                    continue;

                if (!ReferenceEquals(parentElement, element))
                    inheritFrom = cascade.StyleOf(parentElement);

                break;
            }

            var builder = cascade.StyleOfPseudo(element, source.Name, inheritFrom);
            var pseudo = element.PseudoElementNamed(source.Name)!;
            box.PseudoSource = pseudo;

            var style = pseudo.CascadedStyle!;
            box.AdoptComputedStyle(style);
            box.AdoptLogicalState(builder);
            (box.LineHeightDeclared, box.FontSizeDeclared, box.MathDepthDeclared) = cascade.DeclaredOfPseudo(pseudo);
            RecordElementStyle(box, style);
            box.UsesSiblingPosition = builder.UsesSiblingPosition;
            if (pseudo.HasStatefulCandidates)
                box.CopyStatefulCandidatesFrom(true, pseudo.HasRelationalStatefulCandidates);
        }

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<CssBox, StyleBuilder> VerifiedBuilders = new();

        /// <summary>
        /// For tests: makes the style of an element again on a <see cref="StyleBuilder"/> that has no box - the starting style and every declaration, run on the builder - and throws when it
        /// differs from the one the box got, property by property. The builder inherits from the builder of the nearest ancestor box that had one, as the box does from its parent.
        /// </summary>
        private static void VerifyBuilderCascade(SharedStyleCheck check, CssValueParser valueParser, CssBox box, CssData cssData, List<IStyleRule> uaRules,
            List<CssData.LayeredStyleRule> authorNormal, List<CssData.LayeredStyleRule> authorImportant)
        {
            // A box that is no element's (the root, a run of text, an anonymous box) has no builder: the nearest ancestor that is one stands for it.
            StyleBuilder? parent = null;
            var ancestorElementUnchecked = false;
            for (var ancestor = box.ParentBox; ancestor is not null && parent is null; ancestor = ancestor.ParentBox)
            {
                if (VerifiedBuilders.TryGetValue(ancestor, out parent)) break;
                if (ancestor.HtmlTag is not null) ancestorElementUnchecked = true;
            }

            if (parent is null && ancestorElementUnchecked)
            {
                check.SkippedBuilders++;
                return;
            }

            var builder = new StyleBuilder(box.HtmlContainer, parent, box, box.HtmlTag, box.IsWithinForeignContent);
            StartStyle(valueParser, builder);
            ApplyDeclarations(valueParser, builder, cssData, uaRules, authorNormal, authorImportant, new PendingVarMap());

            var onBox = CssUtils.SnapshotProperties(box);
            var onBuilder = CssUtils.SnapshotProperties(builder);
            var differing = onBox.Where(entry => onBuilder.TryGetValue(entry.Key, out var other) ? other != entry.Value : true).Select(entry => $"{entry.Key}: box '{entry.Value}' builder '{(onBuilder.TryGetValue(entry.Key, out var v) ? v : null)}'").ToList();
            var customOnBox = CssUtils.SnapshotCustomProperties(box);
            var customOnBuilder = CssUtils.SnapshotCustomProperties(builder);
            if ((customOnBox?.Count ?? 0) != (customOnBuilder?.Count ?? 0) || (customOnBox is not null && customOnBox.Any(entry => customOnBuilder is null || !customOnBuilder.TryGetValue(entry.Key, out var other) || other != entry.Value)))
                differing.Add("custom properties");

            if (differing.Count > 0)
                throw new InvalidOperationException($"The style a builder made for <{box.HtmlTag!.Name}> differs from the box's: " + string.Join("; ", differing.Take(8)));

            check.VerifiedBuilders++;
            FinishInheritedStyle(valueParser, builder);
            VerifiedBuilders.AddOrUpdate(box, builder);
        }

        /// <summary>
        /// Whether <paramref name="shared"/> and the style the cascade just made for <paramref name="box"/> read the same, property by
        /// property. Their own equality is not the question: the cascade makes a fresh list or gradient for each box that declares
        /// one, which that compares by reference, and the shared style holds the first box's.
        /// </summary>
        private static bool StylesEquivalent(ComputedStyle? shared, CssBox box)
        {
            if (shared is null) return false;

            var made = box.ComputedStyle;
            if (Equals(shared, made)) return true;

            var madeProperties = CssUtils.SnapshotProperties(box);
            var madeCustom = CssUtils.SnapshotCustomProperties(box);

            box.AdoptComputedStyle(shared);
            var sharedProperties = CssUtils.SnapshotProperties(box);
            var sharedCustom = CssUtils.SnapshotCustomProperties(box);
            box.AdoptComputedStyle(made);

            return madeProperties.Count == sharedProperties.Count
                && madeProperties.All(pair => sharedProperties.TryGetValue(pair.Key, out var value) && value == pair.Value)
                && (madeCustom?.Count ?? 0) == (sharedCustom?.Count ?? 0)
                && (madeCustom is null || madeCustom.All(pair => sharedCustom!.TryGetValue(pair.Key, out var value) && value == pair.Value));
        }


        /// <summary>What a verifying cascade found: how many cached styles it compared.</summary>
        internal sealed class SharedStyleCheck
        {
            internal int Verified;

            /// <summary>How many of them were an element's, shared with a sibling (<see cref="Verified"/> counts the text and anonymous boxes').</summary>
            internal int VerifiedElements;

            /// <summary>How many of them an element took from the matched-properties cache (<see cref="MatchedPropertiesCache"/>).</summary>
            internal int VerifiedMatched;

            /// <summary>How many elements had their style made again on a <see cref="StyleBuilder"/>, with no box, and found the same.</summary>
            internal int VerifiedBuilders;

            /// <summary>How many elements could not be checked that way because no ancestor of theirs had been.</summary>
            internal int SkippedBuilders;

            /// <summary>The names of the tags whose elements took a style from the matched-properties cache.</summary>
            internal HashSet<string> MatchedTags { get; } = [with(StringComparer.OrdinalIgnoreCase)];
        }

        /// <summary>Makes every element apply its own declarations, as before a style could be taken from the matched-properties cache. For tests that check the two agree.</summary>
        internal static readonly System.Threading.AsyncLocal<bool> DisableMatchedPropertiesCache = new();

        /// <summary>
        /// Whether the style <paramref name="box"/> ends up with is a function of what <see cref="MatchedPropertiesCache"/> keys on. Not when it has an inline
        /// style (parsed per element), custom properties above or on it (each box takes its own copy), is animated, is foreign content (case-sensitive attribute
        /// names), is generated, or is a <c>table</c>, <c>td</c> or <c>th</c> (presentational hints read the table's attributes and legacy <c>center</c> ancestors).
        /// </summary>
        /// <summary>
        /// Whether the style <paramref name="box"/> ended up with holds the custom properties its parent has, as that very dictionary: it declared none and none was left out of
        /// the inherited copy (an <c>@property</c> with <c>inherits: false</c>). A style kept for another element to take must be one it has no more to say of than that, as
        /// the keys it is found by hold the dictionary as the box came into the cascade with it.
        /// </summary>
        private static bool DeclaresNoCustomProperties(CssBox box) => ReferenceEquals(box.CustomProperties, box.ParentBox?.CustomProperties);

        private static bool CanUseMatchedProperties(CssBox box, HtmlTag tag, CssBox parent)
        {
            if (DisableMatchedPropertiesCache.Value || box.IsPseudoElement || IsInsideFormula(box)) return false;
            if (tag.HasAttribute("style")) return false;

            var container = box.HtmlContainer;
            if (container?.AnimationProgress is not null || container?.AnimationClock is not null) return false;

            return !(tag.Name.Equals(HtmlConstants.Table, StringComparison.OrdinalIgnoreCase)
                || tag.Name.Equals(HtmlConstants.Td, StringComparison.OrdinalIgnoreCase)
                || tag.Name.Equals(HtmlConstants.Th, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>Makes every element take its own cascade, as before siblings could share a style. For tests that check the two agree.</summary>
        internal static readonly System.Threading.AsyncLocal<bool> DisableSiblingStyleSharing = new();

        /// <summary>
        /// The styles the children of one box have been given so far, by what they were given them for: tag, attributes, box type and
        /// the style the box came into the cascade with. Lives for the loop over that box's children and no longer.
        /// </summary>
        private sealed class SiblingStyles
        {
            // A parent with this many different kinds of child is not a table row or a list; stop looking rather than scan.
            private const int Limit = 8;

            private List<SiblingStyle>? _entries;

            internal SiblingStyle? Find(HtmlTag tag, Type boxType, ComputedStyle before)
            {
                if (_entries is null) return null;

                foreach (var entry in _entries)
                {
                    if (ReferenceEquals(entry.Before, before) && entry.BoxType == boxType && entry.Tag.HasSameSignature(tag)) return entry;
                }

                return null;
            }

            internal SiblingStyle? Add(HtmlTag tag, Type boxType, ComputedStyle before, bool eligible)
            {
                _entries ??= [];
                if (_entries.Count >= Limit) return null;

                var entry = new SiblingStyle(tag, boxType, before, eligible);
                _entries.Add(entry);
                return entry;
            }
        }

        private sealed class SiblingStyle(HtmlTag tag, Type boxType, ComputedStyle before, bool eligible)
        {
            /// <summary>The style the first of them had before box generation adjusted it (<see cref="PeachBrackets.Dom.Element.CascadedStyle"/>).</summary>
            internal ComputedStyle? ElementStyle { get; set; }

            internal HtmlTag Tag { get; } = tag;

            internal Type BoxType { get; } = boxType;

            internal ComputedStyle Before { get; } = before;

            /// <summary>Whether siblings like it may share its style at all; decided once, for the first.</summary>
            internal bool Eligible { get; } = eligible;

            /// <summary>Whether a rule that reads the interaction state is among the candidates of siblings like it (see <see cref="CssBox.HasStatefulCandidates"/>).</summary>
            internal bool Stateful { get; set; }

            internal bool StatefulRelational { get; set; }

            /// <summary>The style the first of them ended up with, once it has one worth sharing.</summary>
            internal ComputedStyle? Style { get; set; }

            /// <summary>What blockification found out about the first of them (<see cref="CssBox.WasBlockLevelBeforeBlockification"/>), which is not in the style it shares.</summary>
            internal bool? WasBlockLevel { get; set; }
        }

        // The cross-boundary rules for a box, in the lists the cascade applies in ascending precedence. CSS Scoping 1 / Cascade 5 §6.4.1 order by context, not
        // by specificity: for normal declarations the outer context wins, for !important the inner one does. The shadow tree's own rules (:host, ::slotted()) are
        // the inner context to the tree of the box they style; the rules a ::part() is in are the outer one to the box.
        internal static (List<CssData.LayeredStyleRule> Normal, List<CssData.LayeredStyleRule> Important) AddShadowRules(
            MediaQueryContext media, CssBox box, CssData documentData, ContainerQuerySizes? containerSizes,
            List<CssData.LayeredStyleRule> normal, List<CssData.LayeredStyleRule> important)
        {
            if (box.ShadowRoot is { StyleData: { } hostData } shadow)
            {
                var (hostNormal, hostImportant) = hostData.GetShadowRulesForCascade(media, box, ShadowStyleMatching.SubjectKinds.Host, new ShadowMatchState { RuleScope = shadow }, containerSizes);
                if (hostNormal.Count > 0) normal = [.. hostNormal, .. normal];
                if (hostImportant.Count > 0) important = [.. important, .. hostImportant];
            }

            if (box.AssignedSlot is { TreeScope: { StyleData: { } slotData } slotScope } slot)
            {
                var (slottedNormal, slottedImportant) = slotData.GetShadowRulesForCascade(media, slot, ShadowStyleMatching.SubjectKinds.Slotted, new ShadowMatchState { RuleScope = slotScope, Slotted = box }, containerSizes);
                if (slottedNormal.Count > 0) normal = [.. slottedNormal, .. normal];
                if (slottedImportant.Count > 0) important = [.. important, .. slottedImportant];
            }

            if (box.TreeScope is { } scope && box.HtmlTag?.HasAttribute("part") == true)
            {
                var names = ShadowStyleMatching.PartNamesOf(box);
                while (scope is not null && names.Count > 0)
                {
                    var host = scope.Host;
                    var outer = host.TreeScope;
                    var outerData = outer?.StyleData ?? documentData;
                    var (partNormal, partImportant) = outerData.GetShadowRulesForCascade(media, host, ShadowStyleMatching.SubjectKinds.Part, new ShadowMatchState { RuleScope = outer, PartTarget = box, PartNames = names }, containerSizes);
                    if (partNormal.Count > 0) normal = [.. normal, .. partNormal];
                    if (partImportant.Count > 0) important = [.. partImportant, .. important];

                    // A host in a shadow tree passes some of the names on through exportparts, for the tree it is in to style by.
                    names = ShadowStyleMatching.ExportedNames(host, names);
                    scope = outer;
                }
            }

            return (normal, important);
        }

        /// <summary>
        /// The rules that cross a shadow tree's boundary (see the box overload) for an element: the rules that reach across a shadow tree's boundary to it, found from the DOM's own shadow roots and slot assignment - its
        /// host's <c>:host</c> rules, the <c>::slotted()</c> rules of the slot it is assigned to, and the <c>::part()</c> rules of the trees outside the one it is in.
        /// </summary>
        internal static (List<CssData.LayeredStyleRule> Normal, List<CssData.LayeredStyleRule> Important) AddShadowRulesOfElement(
            MediaQueryContext media, PeachBrackets.Dom.Element element, CssData documentData, ContainerQuerySizes? containerSizes,
            List<CssData.LayeredStyleRule> normal, List<CssData.LayeredStyleRule> important)
        {
            if (element.AttachedShadowRoot?.LayoutScope is { StyleData: { } hostData } shadow)
            {
                var (hostNormal, hostImportant) = hostData.GetShadowRulesForCascade(media, element, ShadowStyleMatching.SubjectKinds.Host, new ShadowMatchState { RuleScope = shadow }, containerSizes);
                if (hostNormal.Count > 0) normal = [.. hostNormal, .. normal];
                if (hostImportant.Count > 0) important = [.. important, .. hostImportant];
            }

            if (element.AssignedSlot is { } slot && ShadowStyleMatching.TreeScopeOf(slot) is { StyleData: { } slotData } slotScope)
            {
                var (slottedNormal, slottedImportant) = slotData.GetShadowRulesForCascade(media, slot, ShadowStyleMatching.SubjectKinds.Slotted, new ShadowMatchState { RuleScope = slotScope, Slotted = element }, containerSizes);
                if (slottedNormal.Count > 0) normal = [.. slottedNormal, .. normal];
                if (slottedImportant.Count > 0) important = [.. important, .. slottedImportant];
            }

            if (ShadowStyleMatching.TreeScopeOf(element) is { } scope && element.HasAttribute("part"))
            {
                var names = ShadowStyleMatching.PartNamesOf(element);
                while (scope is not null && names.Count > 0 && scope.DomRoot?.Host is { } host)
                {
                    var outer = ShadowStyleMatching.TreeScopeOf(host);
                    var outerData = outer?.StyleData ?? documentData;
                    var (partNormal, partImportant) = outerData.GetShadowRulesForCascade(media, host, ShadowStyleMatching.SubjectKinds.Part, new ShadowMatchState { RuleScope = outer, PartTarget = element, PartNames = names }, containerSizes);
                    if (partNormal.Count > 0) normal = [.. normal, .. partNormal];
                    if (partImportant.Count > 0) important = [.. partImportant, .. important];

                    names = ShadowStyleMatching.ExportedNames(host, names);
                    scope = outer;
                }
            }

            return (normal, important);
        }

        // Keeps what an element computes to (before box generation adjusts it) on the element, or on its pseudo-element's name when the box is one.
        private static void RecordElementStyle(CssBox box, ComputedStyle? style)
        {
            if (style is null)
                return;

            if (!box.IsPseudoElement)
            {
                if (box.HtmlTag?.Node is { } element)
                    element.CascadedStyle = style;

                return;
            }

            var name = box.IsBeforePseudoElement ? "before" : box.IsAfterPseudoElement ? "after" : box.IsMarkerPseudoElement ? "marker"
                : box.IsFirstLetterPseudoElement ? "first-letter" : box.IsPlaceholderPseudoElement ? "placeholder" : null;
            if (name is null)
                return;

            var origin = box.ParentBox;
            while (origin is not null && origin.HtmlTag?.Node is null)
                origin = origin.ParentBox;

            // A first-letter box is a child of the element its text sits in, which is not always the element the rule matched (div::first-letter splits the letter off a span inside it):
            // the pseudo-element belongs to the one the rule matched, and inherits from the one its box is the child of.
            var owner = box.IsFirstLetterPseudoElement && box.FirstLetterOriginatingBox?.HtmlTag?.Node is { } originating ? originating : origin?.HtmlTag?.Node;
            if (owner is not null)
            {
                (owner.PseudoCascadedStyles ??= [])[name] = style;
                if (origin?.HtmlTag?.Node is { } structuralParent && !ReferenceEquals(structuralParent, owner))
                    (owner.PseudoInheritFrom ??= [])[name] = structuralParent;
            }
        }

        /// <summary>
        /// Applies style to all boxes in the tree.<br/>
        /// If the html tag has style defined for each apply that style to the css box of the tag.<br/>
        /// If the html tag has "class" attribute and the class name has style defined apply that style on the tag css box.<br/>
        /// If the html tag has "style" attribute parse it and apply the parsed style on the tag css box.<br/>
        /// </summary>
        /// <param name="valueParser">the css value parser to use</param>
        /// <param name="box">the box to apply the style to</param>
        /// <param name="cssData">the style data for the html</param>
        /// <param name="media">The media type to apply styles to</param>
        /// <param name="containerSizes">See <see cref="GenerateCssTree"/>'s parameter of the same name.</param>
        /// <param name="displayContentsShells">Where a <c>display: contents</c> element is recorded, in document
        /// order (this walk is pre-order), for <see cref="FlattenDisplayContents"/>. Null for a cascade of one
        /// synthesized box (a marker, a footnote call, a placeholder, a first-letter box), none of which can be
        /// spliced - <see cref="ResolveDisplayContents"/> computes such a box's <c>contents</c> to <c>inline</c>.</param>
        /// <param name="siblings">The styles the box's earlier siblings were given, which it may share when it is the same element as
        /// one of them (see <see cref="SiblingStyles"/>); null for a box cascaded on its own.</param>
        /// <param name="documentData">The style sheets of the document's own tree, which a box not in a shadow tree is styled by when it is under one that is;
        /// null on the call from the root, where <paramref name="cssData"/> is them.</param>
        private static void CascadeApplyStyles(CssValueParser valueParser, CssBox box, CssData cssData, MediaQueryContext media, ContainerQuerySizes? containerSizes = null, List<CssBox>? displayContentsShells = null, SiblingStyles? siblings = null, CssData? documentData = null)
        {
            // A box cascaded on its own does not know the path above it, so the filter it passes down says nothing and rules out no rule.
            var unknownPath = default(AncestorBloomFilter);

            // An element's box cascaded on its own (a restyle in place, a part of the tree made again) takes its style from the element cascade too, which starts from the styles of the boxes above it.
            var savedElementCascade = ActiveElementCascade.Value;
            var savedDirection = PeachBrackets.Dom.Element.ResolveDirectionForMatching;
            var savedOverrides = PeachBrackets.Dom.Element.MatchingOverrides;
            var started = false;
            if (savedElementCascade is null && (UseElementCascade.Value ?? ElementCascadeByDefault) && box.HtmlContainer is { } container && (box.HtmlTag?.Node is not null && !box.IsPseudoElement || box.PseudoSource is not null))
            {
                var cascade = new ElementCascade(container, valueParser, cssData, media, containerSizes);
                if (cascade.CanStyle(box))
                {
                    cascade.SeedAncestorsOf(box);
                    ActiveElementCascade.Value = cascade;
                    PeachBrackets.Dom.Element.ResolveDirectionForMatching = true;
                    PeachBrackets.Dom.Element.MatchingOverrides = MatchingOverridesOf(container);
                    started = true;
                }
            }

            try
            {
                CascadeApplyStylesAlongPath(valueParser, box, cssData, media, ref unknownPath, containerSizes, displayContentsShells, siblings, documentData);
            }
            finally
            {
                if (started)
                {
                    ActiveElementCascade.Value = savedElementCascade;
                    PeachBrackets.Dom.Element.ResolveDirectionForMatching = savedDirection;
                    PeachBrackets.Dom.Element.MatchingOverrides = savedOverrides;
                }
            }
        }

        /// <summary>
        /// Steps 3 to 9 of the cascade, which write the style an element computes to: the user-agent rules, the presentational hints, the author rules, the <c>style</c> attribute,
        /// the animation origin, the important declarations of each origin, and the <c>var()</c> references once every custom property is final. It reads and writes the style
        /// <paramref name="box"/> carries and the element's tag and attributes, and nothing of the box tree, so a carrier that is no box's can be cascaded the same way.
        /// </summary>
        internal static void ApplyDeclarations(CssValueParser valueParser, StyleCarrier box, CssData cssData, List<IStyleRule> uaRules,
            List<CssData.LayeredStyleRule> authorNormal, List<CssData.LayeredStyleRule> authorImportant, PendingVarMap pendingVarProperties)
        {
            // Inline style is parsed up front - parsing is pure text -> rule with no cascade side
            // effects, so hoisting it here (ahead of TranslateAttributes, which still runs at its
            // original point below) doesn't change behavior, and lets RulesUseRevertKeyword below
            // see it too.
            //
            // A style="..." attribute's text is always a flat declaration list - never a full rule (no
            // selector, no braces) - so this parses it directly into a bare StyleRule's StyleDeclaration
            // (StylesheetParser.AppendDeclarations, the same primitive AssignCustomPropertyDeclaration's
            // var()-reparse already uses via StylesheetParser.Default below) rather than wrapping it as
            // "* { ... }" and running the full stylesheet pipeline - tokenizing an unused "*" selector,
            // rule/brace handling, a whole Stylesheet/StylesheetText wrapper - just to reach the same
            // declarations. AssignCssBlock only ever reads stylesheetRule.Style; nothing downstream reads
            // this rule's Selector/SelectorText, so the constructor's default "match everything" selector
            // is simply unused, not incorrect.
            IStyleRule? inlineRule = null;
            if (box.ElementTag != null && box.ElementTag.HasAttribute("style") && (box.HtmlContainer?.StylePolicy is not { } stylePolicy || stylePolicy.AllowsStyleAttribute(box.ElementTag.TryGetAttribute("style")!)))
            {
                var styleAttributeText = box.ElementTag.TryGetAttribute("style")!;
                // Machine-generated markup often repeats the same style="..." text across many
                // elements (e.g. every cell in a table), so the parsed rule is cached by its raw
                // attribute text on valueParser rather than re-tokenized per box.
                inlineRule = valueParser.GetOrParseInlineStyleRule(styleAttributeText, box.HtmlContainer?.DocumentMode == DocumentMode.Quirks);
            }

            // The relatively expensive property/custom-property snapshots below are only ever read
            // back when a later phase's declaration is literally revert/revert-layer (see
            // AssignCssBlock/AssignCustomPropertyDeclaration), which is rare - so each is only
            // captured when something that will actually consult it uses one of those keywords.
            var authorUsesRevert = RulesUseRevertKeyword(authorNormal);
            var uaUsesRevert = RulesUseRevertKeyword(uaRules);
            var inlineUsesRevert = inlineRule is not null && RulesUseRevertKeyword([inlineRule]);

            // revert-layer only needs the per-layer banding (and its snapshots) when the document
            // actually declares cascade layers and an author rule uses the keyword.
            var captureLayerBands = cssData.HasCascadeLayers && RulesUseRevertLayerKeyword(authorNormal);

            // Cascade precedence (lowest to highest, i.e. applied in this order so "last write wins"
            // naturally produces the correct winner): UA-normal, Author-normal (inline-normal wins
            // ties within this tier), Author-!important (inline-!important wins ties within this
            // tier), UA-!important (per spec, origin order REVERSES for !important, so it's applied -
            // and wins - last). Each phase's revert/revert-layer target is a snapshot of the box's
            // state immediately before that phase ran - generalizing the pre-existing (and already
            // tested) "revert = state right before this phase" model uniformly across all six phases,
            // rather than a stricter, more formally origin-pure model.

            // 3. UA normal (no cascade layers in the UA sheet, so revert-layer target == revert target)
            AssignCssBlocks(valueParser, box, uaRules, importantPass: false, null, null, null, null, pendingVarProperties);
            // A keyframe's `revert` rolls back to this same UA-level state (the animation origin counts as author
            // origin for revert, CSS Cascade 5 §7.3.4), so it asks for the snapshot too.
            var needsUaSnapshot = authorUsesRevert || box.HtmlContainer?.KeyframesUseRevert == true;
            var uaSnapshot = needsUaSnapshot ? CssUtils.SnapshotProperties(box) : null;
            var uaCustomSnapshot = needsUaSnapshot ? CssUtils.SnapshotCustomProperties(box) : null;

            // Presentational hints (width="", bgcolor="", align="", ...) are applied HERE, between the
            // UA sheet and the author sheets: HTML maps them to declarations that sit at the very start
            // of the author origin with zero specificity, so ANY author rule beats them. Applying them
            // after the author rules instead let <svg width="500"> override a `.logo { width: 365px }`
            // rule - only an inline style could win - which is exactly backwards. Captured after
            // uaSnapshot deliberately: `revert` in an author rule rolls back past the hints, since the
            // hints are themselves author-origin.
            if (box.ElementTag != null)
            {
                TranslateAttributes(box.ElementTag, box, valueParser);
                TranslateTableCellAttributes(box);
            }

            // 4. Author normal — applied in ascending layer-rank bands so revert-layer can roll back to
            // the state before each layer (= all lower-priority layers + prior origins).
            ApplyAuthorRulesInLayerBands(valueParser, box, authorNormal, importantPass: false, uaSnapshot, uaCustomSnapshot, captureLayerBands, pendingVarProperties);
            var needsAuthorNormalSnapshot = inlineUsesRevert || authorUsesRevert;
            var authorNormalSnapshot = needsAuthorNormalSnapshot ? CssUtils.SnapshotProperties(box) : null;
            var authorNormalCustomSnapshot = needsAuthorNormalSnapshot ? CssUtils.SnapshotCustomProperties(box) : null;

            // 5. Inline normal; revert target is the author-normal-applied state (unchanged from
            // before this restructure)
            var inlineNormalSnapshot = authorNormalSnapshot;
            var inlineNormalCustomSnapshot = authorNormalCustomSnapshot;
            if (inlineRule is not null)
            {
                AssignCssBlock(valueParser, box, inlineRule, importantPass: false, authorNormalSnapshot, authorNormalSnapshot, authorNormalCustomSnapshot, authorNormalCustomSnapshot, pendingVarProperties);
                var needsInlineNormalSnapshot = authorUsesRevert;
                inlineNormalSnapshot = needsInlineNormalSnapshot ? CssUtils.SnapshotProperties(box) : null;
                inlineNormalCustomSnapshot = needsInlineNormalSnapshot ? CssUtils.SnapshotCustomProperties(box) : null;
            }

            // 5b. Animations. The animation origin sits between normal and important declarations (CSS Cascade
            // 4 §6.1), so this is its place: it overrides everything above and is overridden by the
            // !important phases below. Skipped outright, and at no cost, unless a snapshot was asked for.
            if (box.HtmlContainer?.AnimationProgress is { } animationProgress)
            {
                var colorIsImportant = false;
                HashSet<string>? importantCustomProperties = null;
                if (box.HtmlContainer.Keyframes.Count > 0)
                    colorIsImportant = PreApplyImportantForAnimation(valueParser, box, authorImportant, inlineRule, pendingVarProperties, importantCustomProperties ??= [with(StringComparer.Ordinal)]);

                AnimationApplier.Apply(valueParser, box, animationProgress, pendingVarProperties, uaSnapshot, colorIsImportant, importantCustomProperties);
            }
            else if (box.HtmlContainer?.AnimationClock is { HasOverrides: true } liveClock)
            {
                // A running animation: the values the clock last gave this box stand in the animation origin, so a box cascaded again (one a
                // font-size animation inherits through) keeps them and what inherits from it sees them.
                liveClock.ApplyLiveValues(valueParser, box);
            }

            // 6. Author !important. Note: this means an author-!important "revert" can roll back to
            // a value inline *normal* style just set, not all the way back to the UA snapshot - a
            // deliberate choice for mechanical consistency with the rest of this "snapshot = state
            // right before this phase" model, rather than a stricter per-origin reading of the spec.
            // The built-in UA stylesheet has no !important rules, so this combination (revert inside
            // an author-!important declaration, interacting with a preceding inline-normal value) is
            // untested territory in real usage; documenting it here rather than resolving it silently.
            // Applied in DESCENDING layer-rank bands (unlayered first/loses, earliest layer last/wins),
            // so revert-layer in an !important declaration reveals the lower-priority !important layers.
            ApplyAuthorRulesInLayerBands(valueParser, box, authorImportant, importantPass: true, inlineNormalSnapshot, inlineNormalCustomSnapshot, captureLayerBands, pendingVarProperties);
            var needsAuthorImportantSnapshot = inlineUsesRevert || uaUsesRevert;
            var authorImportantSnapshot = needsAuthorImportantSnapshot ? CssUtils.SnapshotProperties(box) : null;
            var authorImportantCustomSnapshot = needsAuthorImportantSnapshot ? CssUtils.SnapshotCustomProperties(box) : null;

            // 7. Inline !important
            var afterInlineImportantSnapshot = authorImportantSnapshot;
            var afterInlineImportantCustomSnapshot = authorImportantCustomSnapshot;
            if (inlineRule is not null)
            {
                AssignCssBlock(valueParser, box, inlineRule, importantPass: true, authorImportantSnapshot, authorImportantSnapshot, authorImportantCustomSnapshot, authorImportantCustomSnapshot, pendingVarProperties);
                var needsAfterInlineImportantSnapshot = uaUsesRevert;
                afterInlineImportantSnapshot = needsAfterInlineImportantSnapshot ? CssUtils.SnapshotProperties(box) : null;
                afterInlineImportantCustomSnapshot = needsAfterInlineImportantSnapshot ? CssUtils.SnapshotCustomProperties(box) : null;
            }

            // 8. UA !important - applied globally last so it wins over everything else, per spec's
            // origin reversal for the !important tier.
            AssignCssBlocks(valueParser, box, uaRules, importantPass: true, afterInlineImportantSnapshot, afterInlineImportantSnapshot, afterInlineImportantCustomSnapshot, afterInlineImportantCustomSnapshot, pendingVarProperties);

            // 9. Resolve var() references now that every custom property's final cascaded value is known
            ResolveDeferredVarProperties(valueParser, box, pendingVarProperties);
        }

        /// <summary>
        /// Steps 1 and 2 of the cascade: the style an element starts from, before a declaration is applied. Every property takes its initial value, the inherited ones are
        /// handed down from the parent, and the two rules of the HTML rendering section and the quirks mode standard that are not declarations (a <c>th</c>'s centered text, a
        /// table's color in quirks mode) are applied. It reads the style and the parent <paramref name="box"/> carries, and nothing of the box tree.
        /// </summary>
        internal static void StartStyle(CssValueParser valueParser, StyleCarrier box)
        {
            if (!ReferenceEquals(box.ComputedStyle, ComputedStyle.Default))
            {
                // Re-pointing at ComputedStyle.Default IS the all-initial state this loop reconstructs,
                // so for an anonymous box the loop is several hundred property parses to reach a state
                // one assignment away. Every area is copy-on-write, so restoring the display below forks
                // it straight back.
                //
                // WHY THIS IS SAFE, and it is not "because the only divergence is a structural display
                // write" - that was the original justification here and it is wrong. Instrumenting the
                // branch over a 26-document corpus: of 2,031 boxes reaching it, 2,005 still hold the
                // INITIAL display. They are pseudo-elements (1,971 ::before/::after, 34 ::marker) that
                // CssData's synthesis forked by calling InheritStyle on them, out of band, before their
                // own cascade pass ever ran.
                //
                // It is safe for a broader reason: this is a full state overwrite, equivalent to the old
                // loop for ANY prior divergence rather than for one known cause. The loop discarded every
                // non-display property unconditionally too, and box.InheritStyle() re-runs immediately
                // below regardless of which branch is taken, so whatever an out-of-band write left behind
                // is re-derived either way. An element-backed box still takes the loop: it has author
                // declarations to apply over the top.
                if (box.ElementTag is null)
                {
                    var structuralDisplay = box.Display;
                    box.ResetComputedStyleToInitial();
                    box.Display = structuralDisplay;
                }
                else
                {
                    foreach (var (name, initial) in CssDefaults.InitialValues)
                    {
                        if (initial is null) continue;
                        CssUtils.SetPropertyValue(valueParser, box, name, initial);
                    }
                }
            }

            // The three properties whose Default-singleton state is NOT what re-parsing their initial
            // value produces (see the audit above) - now needed on the reset path too, which lands a box
            // in exactly the same state a never-touched one is in.
            if (ReferenceEquals(box.ComputedStyle, ComputedStyle.Default) || box.ElementTag is null)
            {
                CssUtils.SetPropertyValue(valueParser, box, PropertyNames.FontFamily, CssDefaults.GetInitialValue(PropertyNames.FontFamily)!);
                CssUtils.SetPropertyValue(valueParser, box, PropertyNames.GridTemplateColumns, CssDefaults.GetInitialValue(PropertyNames.GridTemplateColumns)!);
                CssUtils.SetPropertyValue(valueParser, box, PropertyNames.GridTemplateRows, CssDefaults.GetInitialValue(PropertyNames.GridTemplateRows)!);
            }

            // 2. Inherit inheritable properties from parent
            box.InheritStyle();

            // HTML Standard, rendering: "User agents are expected to have a rule in their user agent
            // style sheet that matches th elements that have a parent node whose computed value for the
            // 'text-align' property is its initial value, whose declaration block consists of just a
            // single declaration that sets the 'text-align' property to the value 'center'." This is not
            // a flat `th { text-align: center }` UA rule - that would override an ancestor's own
            // text-align (even one that merely re-asserts the initial value) the same way it overrides
            // an unset one, which is exactly backwards (wpt css-tables/th-text-align). Applied here,
            // right after inheritance and before any UA/author/inline declaration, at exactly the
            // CssProperty state inheritance alone would have left the th in - so a real declaration on
            // the th itself (even `text-align: inherit`) still overrides it normally in the phases below.
            if (box.ElementTag is { } thTag && thTag.Name.Equals(HtmlConstants.Th, StringComparison.OrdinalIgnoreCase)
                && box.ComputedStyle.Text.TextAlignAll.Value == HorizontalAlignment.Start
                && box.ComputedStyle.Text.TextAlignLast.Value == TextAlignLast.Auto)
            {
                // "text-align" itself is a shorthand (expanded to these two longhands only by the CSS-OM
                // parsing layer, PeachBrackets.Css.TextAlignProperty) - CssUtils.SetPropertyValue only
                // ever reaches a registered longhand, so the shorthand name here would silently no-op.
                CssUtils.SetPropertyValue(valueParser, box, PropertyNames.TextAlignAll, Keywords.Center);
                CssUtils.SetPropertyValue(valueParser, box, PropertyNames.TextAlignLast, Keywords.Auto);
            }

            // Quirks Mode Standard 3.12: in quirks mode a table that nothing gives a color takes the body's color, not its parent's, so a table in a
            // colored div is not that color. What the rules below declare (the user-agent sheet's too) still replaces it.
            if (box.ElementTag is { } quirkTag && quirkTag.Name.Equals(HtmlConstants.Table, StringComparison.OrdinalIgnoreCase)
                && box.HtmlContainer?.DocumentMode == DocumentMode.Quirks)
            {
                for (var ancestor = box.ParentCarrier; ancestor is not null; ancestor = ancestor.ParentCarrier)
                {
                    if (ancestor.ElementTag is { } ancestorTag && ancestorTag.Name.Equals("body", StringComparison.OrdinalIgnoreCase))
                    {
                        if (CssUtils.GetPropertyValue(ancestor, PropertyNames.Color) is { } bodyColor)
                            CssUtils.SetPropertyValue(valueParser, box, PropertyNames.Color, bodyColor);
                        break;
                    }
                }
            }
        }

        // CascadeApplyStyles with the path above the box: "ancestors" holds the tag, id and class names of the boxes above it on the way down from the
        // root, kept as the walk enters and leaves a box, so a rule that needs an ancestor the path does not have is dropped without a walk up the tree.
        private static void CascadeApplyStylesAlongPath(CssValueParser valueParser, CssBox box, CssData cssData, MediaQueryContext media, ref AncestorBloomFilter ancestors, ContainerQuerySizes? containerSizes = null, List<CssBox>? displayContentsShells = null, SiblingStyles? siblings = null, CssData? documentData = null)
        {
            PeachBrackets.Utilities.StackGuard.Ensure();

            // A text or anonymous box is not an element: no rule or attribute reaches it (CSS Cascade 4 §1.1/§7.2: it only inherits),
            // so what the steps below make of it is a function of the style it comes in with and its parent's. Every text box under
            // a parent of one style gets the same result, which the cascade of a long table was recomputing for each of them. A
            // parent with custom properties is left out (each child takes its own copy of the dictionary), as is a document being
            // animated (the sampled values are applied per box).
            // What the element computes to before box generation adjusts it, taken after step 9 below (or from the style it shares).
            ComputedStyle? elementStyle = null;
            var inheritedOnly = box.HtmlTag is null && !box.IsPseudoElement
                && box.ParentBox is not null
                && box.HtmlContainer?.AnimationProgress is null && box.HtmlContainer?.LiveOverridesActive != true;
            var inheritedOnlyKey = inheritedOnly ? (box.ComputedStyle, box.ParentBox!.ComputedStyle) : default;
            var verifyingInheritedOnly = false;
            ComputedStyle? sharedStyle = null;
            if (inheritedOnly && valueParser.InheritedOnlyStyles.TryGetValue(inheritedOnlyKey, out sharedStyle))
            {
                if (VerifySharedStyles.Value is not null) verifyingInheritedOnly = true;
                else
                {
                    box.AdoptComputedStyle(sharedStyle);
                    goto styleSettled;
                }
            }

            if (ActiveElementCascade.Value is { } elementCascade && VerifySharedStyles.Value is null && elementCascade.CanStyle(box))
            {
                if (box.IsPseudoElement) AdoptPseudoElementStyle(box, elementCascade);
                else AdoptElementStyle(valueParser, box, elementCascade, box.HtmlTag!.Node!);
                FinishStyle(valueParser, box, displayContentsShells);
                goto styleSettled;
            }

            // An element is cascaded once per box, but the next element under the same parent with the same tag and attributes - the
            // next cell of a row, the next row of a body - is usually given the same style by the same rules. When no rule that could
            // reach it depends on anything else about it (CssData.CanShareStyleAmongSiblings: its position among its siblings, what it
            // contains, a box or mark that matching it would add), it adopts the one the first of them ended up with and skips the
            // matching and applying. The same things as for a text box are left out; so is foreign content, whose attribute names are
            // case-sensitive. The check is made for the first of them, once.
            SiblingStyle? sibling = null;
            var verifyingSibling = false;
            var boxesBefore = 0;
            var shellsBefore = 0;
            var firstLetterBefore = false;
            if (!inheritedOnly && siblings is not null && box.HtmlTag is { } elementTag && !IsInsideFormula(box)
                && box.ShadowRoot is null && box.AssignedSlot is null && !box.IsShadowSlot && !elementTag.HasAttribute("part")
                && !DisableSiblingStyleSharing.Value
                && box.ParentBox is not null
                && box.HtmlContainer?.AnimationProgress is null && box.HtmlContainer?.LiveOverridesActive != true)
            {
                sibling = siblings.Find(elementTag, box.GetType(), box.ComputedStyle);
                if (sibling is null)
                {
                    sibling = siblings.Add(elementTag, box.GetType(), box.ComputedStyle, cssData.CanShareStyleAmongSiblings(box));

                    // The siblings that adopt its style see the same candidate rules, so they have the same stateful ones.
                    if (sibling is not null) (sibling.Stateful, sibling.StatefulRelational) = (box.HasStatefulCandidates, box.HasRelationalStatefulCandidates);
                }
                else if (sibling.Style is { } siblingStyle)
                {
                    if (VerifySharedStyles.Value is not null)
                    {
                        verifyingSibling = true;
                        sharedStyle = siblingStyle;
                    }
                    else
                    {
                        box.AdoptComputedStyle(siblingStyle);
                        RecordElementStyle(box, sibling.ElementStyle);
                        box.WasBlockLevelBeforeBlockification = sibling.WasBlockLevel;
                        box.CopyStatefulCandidatesFrom(sibling.Stateful, sibling.StatefulRelational);
                        goto styleSettled;
                    }
                }

                boxesBefore = box.Boxes.Count;
                shellsBefore = displayContentsShells?.Count ?? 0;
                firstLetterBefore = box.MatchesFirstLetterSelector;
            }

            // 1. Defaulting (CSS Cascade & Inheritance 4 §2.1): every property starts at its initial value,
            //    drawn from the single initial-value store. The cascade phases below then override, and the
            //    inherited properties are overwritten from the parent in step 2 — matching the spec's
            //    "specified value = cascaded value, else inherited (if inherited) else initial".
            //
            //    Exception — an anonymous box (no source element) is not laid out from the element tree: its
            //    display is assigned structurally by box generation (CSS Display 3 §1.1 "the box tree";
            //    CSS2 §9.2.1.1 anonymous block boxes; §17.2.1 anonymous table objects; CSS Flexbox §4 anonymous
            //    flex items), NOT by cascading display's initial value. So don't overwrite an element-less
            //    box's structural display with the 'inline' initial.
            //
            //    Fast path: a box whose ComputedStyle is still the shared Default singleton hasn't had
            //    ANY property touched yet - and every area's own Default is itself sourced from this same
            //    CssDefaults store (see ComputedStyleAreas.cs), so re-asserting a property's initial value
            //    on such a box is a guaranteed no-op for every property except the ones audited below:
            //    FontFamily (kept null as a "not yet resolved" sentinel - see FontArea); GridTemplateColumns/
            //    Rows (the parsed GridTemplate half of "none" isn't the literal null ComputedStyle.Default's
            //    own initializer uses - see GridArea); and Direction/UnicodeBidi/WritingMode (each a
            //    CssProperty<T>-typed reference value with no equality override, so re-parsing the same
            //    initial-value string always produces a new, reference-distinct instance - see TextArea).
            //    This also correctly still runs the full loop (with its Display-for-anonymous-box exception
            //    above) for any box that HAS already diverged from Default - e.g. an anonymous box whose
            //    Display was assigned structurally before this runs, which is exactly what keeps that
            //    exception meaningful. Verified exhaustively against every CssDefaults entry - see
            //    ComputedStyleTests.CascadeDefaultingLoop_OnAFreshBox_OnlyKnownExceptionsAreNotNoOps.
            StartStyle(valueParser, box);

            // Regular property declarations whose value contains var(...) are deferred here and resolved
            // once, after the whole cascade (all phases below) has finished, so var() sees this box's
            // FINAL custom property values regardless of which phase declared them.
            var pendingVarProperties = new PendingVarMap();

            // Matched rules are already sorted by CssData (specificity ascending, then true source
            // order) - materialize each origin once so both the normal and important passes below
            // reuse the same matched/sorted list instead of re-querying CssData twice per origin.
            List<IStyleRule> uaRules;
            (List<CssData.LayeredStyleRule> Normal, List<CssData.LayeredStyleRule> Important) authorRules;
            using (CssData.BeginAncestorMask(ancestors.MaskForMatching))
            {
                uaRules = cssData.GetUserAgentStyleRules(media, box, containerSizes);
                // Author rules come in BOTH the normal-declaration order and the reversed !important layer
                // order (CSS Cascade 5 §6.4.2), matched once; each rule carries its @layer rank so the
                // author passes below can band rules by layer for revert-layer.
                authorRules = cssData.GetAuthorStyleRulesForCascade(media, box, containerSizes);
            }

            var (authorNormal, authorImportant) = authorRules;

            // The rules that reach across a shadow tree's boundary: its host's :host rules, the ::slotted() rules of the slot it is assigned to, and the
            // ::part() rules of the trees outside the one it is in.
            if (box.HtmlTag is not null && (box.ShadowRoot is not null || box.AssignedSlot is not null || box.TreeScope is not null))
                (authorNormal, authorImportant) = AddShadowRules(media, box, documentData ?? cssData, containerSizes, authorNormal, authorImportant);

            // The style an element gets is made from the rules that matched it, its tag and attributes, the style it came in with and whether its parent lays out items: when
            // an element anywhere in the document had the same of each, it ended up with the style that one got, and applying the declarations again
            // would only make it again (MatchedPropertiesCache). What the apply steps below read of other boxes - a table's attributes for a cell, a
            // legacy <center> for a table - is the reason those tags are left out; CanUseMatchedProperties lists the rest.
            MatchedPropertiesCache.Entry? matchedEntry = null;
            ComputedStyle? matchedBefore = null;
            var matchedParentIsItemContainer = false;
            var matchedHash = 0;
            var matchedEligible = false;
            var verifyingMatched = false;
            var matchedBoxes = 0;
            var matchedShells = 0;
            var matchedFirstLetter = false;
            if (box.HtmlTag is { } matchedTag && box.ParentBox is { } matchedParent && box.ShadowRoot is null && box.AssignedSlot is null && box.TreeScope is null && CanUseMatchedProperties(box, matchedTag, matchedParent))
            {
                matchedEligible = true;
                matchedBefore = box.ComputedStyle;
                matchedParentIsItemContainer = IsFlexOrGridContainer(matchedParent);
                matchedHash = MatchedPropertiesCache.HashOf(matchedTag, box.GetType(), matchedBefore, matchedParentIsItemContainer, uaRules, authorNormal);
                matchedEntry = valueParser.MatchedProperties.Find(matchedHash, matchedTag, box.GetType(), matchedBefore, matchedParentIsItemContainer, uaRules, authorNormal);
                if (matchedEntry is not null)
                {
                    if (VerifySharedStyles.Value is not null || CssData.VerifyIndexedRuleSet)
                    {
                        verifyingMatched = true;
                    }
                    else
                    {
                        box.AdoptComputedStyle(matchedEntry.Style);
                        RecordElementStyle(box, matchedEntry.ElementStyle);
                        box.WasBlockLevelBeforeBlockification = matchedEntry.WasBlockLevel;
                        goto styleSettled;
                    }
                }

                matchedBoxes = box.Boxes.Count;
                matchedShells = displayContentsShells?.Count ?? 0;
                matchedFirstLetter = box.MatchesFirstLetterSelector;
            }

            ApplyDeclarations(valueParser, box, cssData, uaRules, authorNormal, authorImportant, pendingVarProperties);
            if (VerifySharedStyles.Value is { } builderCheck && box.HtmlTag is not null && !box.IsPseudoElement)
                VerifyBuilderCascade(builderCheck, valueParser, box, cssData, uaRules, authorNormal, authorImportant);
            elementStyle = box.ComputedStyle;
            RecordElementStyle(box, elementStyle);

            // 10 onward: what is made of the style the element computed to before the box is laid out (see FinishStyle).
            FinishStyle(valueParser, box, displayContentsShells);

            if (verifyingMatched)
            {
                if (!StylesEquivalent(matchedEntry!.Style, box) || box.Boxes.Count != matchedBoxes
                    || (displayContentsShells?.Count ?? 0) != matchedShells || box.MatchesFirstLetterSelector != matchedFirstLetter
                    || box.WasBlockLevelBeforeBlockification != matchedEntry.WasBlockLevel)
                    throw new InvalidOperationException($"A style taken from the matched-properties cache differs from the one the cascade made: tag {box.HtmlTag?.Name} boxes {matchedBoxes}->{box.Boxes.Count} shells {matchedShells}->{displayContentsShells?.Count ?? 0}");
                if (VerifySharedStyles.Value is { } matchedCheck)
                {
                    matchedCheck.VerifiedMatched++;
                    matchedCheck.MatchedTags.Add(box.HtmlTag!.Name);
                }
            }
            else if (matchedEligible && matchedEntry is null && box.Boxes.Count == matchedBoxes
                && (displayContentsShells?.Count ?? 0) == matchedShells && box.MatchesFirstLetterSelector == matchedFirstLetter
                && DeclaresNoCustomProperties(box) && !box.HasLogicalProperties && box.Position.Value != PositionMode.Fixed
                && !box.UsesSiblingPosition)
            {
                // Not kept for a box whose result is not all in its style: custom properties it declared itself (a copy of the dictionary of its own), a logical longhand
                // (turned physical after the cascade), a fixed box (whose containing block is an ancestor's containment, NormalizeFixedInContainment),
                // or a declaration that read the element's place among its siblings (sibling-index(), sibling-count()): the rules that matched say
                // nothing of that, so two elements the same rules matched get different values from the same declarations.
                valueParser.MatchedProperties.Add(matchedHash, box.HtmlTag!, box.GetType(), matchedBefore!, matchedParentIsItemContainer, uaRules, authorNormal, box.ComputedStyle, box.WasBlockLevelBeforeBlockification, elementStyle);
            }

            if (verifyingInheritedOnly)
            {
                if (!StylesEquivalent(sharedStyle, box))
                    throw new InvalidOperationException("A shared inherited-only style differs from the one the cascade made.");
                VerifySharedStyles.Value!.Verified++;
            }
            else if (inheritedOnly)
            {
                valueParser.InheritedOnlyStyles[inheritedOnlyKey] = box.ComputedStyle;
            }
            else if (verifyingSibling)
            {
                if (!StylesEquivalent(sharedStyle, box) || box.Boxes.Count != boxesBefore
                    || (displayContentsShells?.Count ?? 0) != shellsBefore || box.MatchesFirstLetterSelector != firstLetterBefore)
                    throw new InvalidOperationException("A style shared between siblings differs from the one the cascade made: " + $" boxes {boxesBefore}->{box.Boxes.Count} shells {shellsBefore}->{displayContentsShells?.Count ?? 0} firstLetter {firstLetterBefore}->{box.MatchesFirstLetterSelector} tag {box.HtmlTag?.Name}");
                VerifySharedStyles.Value!.VerifiedElements++;
            }
            else if (sibling is { Eligible: true, Style: null } && box.Boxes.Count == boxesBefore
                && (displayContentsShells?.Count ?? 0) == shellsBefore && box.MatchesFirstLetterSelector == firstLetterBefore
                && DeclaresNoCustomProperties(box) && !box.UsesSiblingPosition
                && !box.HasLogicalProperties)
            {
                // A logical longhand (`inline-size`, `margin-inline-start`...) is kept on the box and turned into its physical property after the cascade, once the writing
                // mode is known (ResolveLogicalProperties), so what the style this box ends with holds is not all it was given: a sibling that adopted it would have
                // the physical result of the first one's cascade only where that resolution had run, and never the logical values themselves.
                sibling.Style = box.ComputedStyle;
                sibling.ElementStyle = elementStyle;
                sibling.WasBlockLevel = box.WasBlockLevelBeforeBlockification;
            }

        styleSettled:
            // What the children inherit is the one set every box with these values shares, not a copy of it.
            if (!ReferenceEquals(box.CustomProperties, box.ParentBox?.CustomProperties))
                box.ShareCustomProperties();

            if (!box.PlaceholderStyleProcessed)
            {
                box.PlaceholderStyleProcessed = true;
                ResolvePlaceholderStyle(valueParser, box, cssData, media, containerSizes);
            }

            // CSS Logical Properties: resolve any of the 24 logical margin/padding/inset/border
            // longhands cascaded onto this box (CssBox.LogicalProperties.cs) to their physical edge, now
            // that this box's own Direction/WritingMode are fully resolved.
            box.ResolveLogicalProperties();
            box.CascadeResult = box.ComputedStyle;

            if (!box.FirstLineProcessed)
            {
                box.FirstLineProcessed = true;
                ResolveFirstLineStyle(valueParser, box, cssData, media, containerSizes);
            }

            // After the block's own first-line style (above, for a box that is one) and before its children are cascaded, which read this.
            ResolveFirstLineInlineStyle(valueParser, box, cssData, media, containerSizes);

            // The cascade still recurses into an inline <svg>/<math>, but their internals are not boxes of the
            // document: an SVG or MathML renderer reads them, and nothing may be lifted out from under it
            // (a shell recorded here would be spliced out of the tree those renderers read). A
            // display: contents on one is ignored - see the accepted gap.
            var childShells = box is CssBoxSvg or CssBoxMath ? null : displayContentsShells;

            // An inline <math> holds its markup as source elements, not boxes, while no rule could change what the math builder
            // reads of them: this is where that is decided, now that the document's stylesheets are known.
            if (box is CssBoxMath { Source: not null } mathBox)
            {
                mathBox.SettleSource(cssData, media, containerSizes);
            }

            var childSiblings = box.Boxes.Count > 1 ? new SiblingStyles() : null;

            // The box is an ancestor of everything below it. The same captured identifiers are counted in and out, so the filter stays balanced
            // whatever happens to the tag in between.
            var idents = box.HtmlTag?.Idents;
            if (idents is not null) ancestors.Enter(idents.TagHash, idents.IdHash, idents.ClassHashes);
            try
            {
                // A box is styled by the sheets of the tree it is in: the document's, or those of the shadow tree (see ShadowRootInfo.StyleData). The
                // document's are the ones this was called with from the root.
                documentData ??= cssData;
                foreach (var childBox in box.Boxes)
                {
                    CascadeApplyStylesAlongPath(valueParser, childBox, childBox.TreeScope?.StyleData ?? documentData, media, ref ancestors, containerSizes, childShells, childSiblings, documentData);
                }
            }
            finally
            {
                if (idents is not null) ancestors.Leave(idents.TagHash, idents.IdHash, idents.ClassHashes);
            }
        }

        /// <summary>
        /// CSS Fonts 4 §2.2.1: the computed value of <c>font-weight: bolder|lighter</c> is the number it
        /// resolves to against the parent's computed weight, and that number is what descendants inherit.
        /// Resolving it here, once, on the box that declared it, keeps a text box (or any descendant)
        /// from inheriting the keyword and stepping it a second time.
        /// </summary>
        private static void ResolveRelativeFontWeight(CssValueParser valueParser, StyleCarrier box)
        {
            var weight = box.FontWeight.Value;
            if (weight.Keyword is not (FontWeightKeyword.Bolder or FontWeightKeyword.Lighter)) return;

            var parentWeight = box.ParentCarrier?.DerivedStyle.ActualNumericWeight ?? 400;
            var resolved = FontWeightResolver.Resolve(weight, parentWeight);
            CssUtils.SetPropertyValue(valueParser, box, PropertyNames.FontWeight, resolved.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        /// <summary>
        /// Resolves an empty input's <c>::placeholder</c> through the ordinary cascade into a detached
        /// style box. The pseudo-element is not inserted into the layout tree because its text is
        /// painted only inside the AcroForm widget's replaceable <c>/Tx</c> appearance region.
        /// </summary>
        private static void ResolvePlaceholderStyle(CssValueParser valueParser, CssBox box, CssData cssData,
            MediaQueryContext media, ContainerQuerySizes? containerSizes)
        {
            if (!FormFieldMapper.IsPlaceholderShown(box)) return;

            var placeholderBox = new CssBox(box, null)
            {
                IsPlaceholderPseudoElement = true,
                PseudoSource = box.HtmlTag?.Node?.AddPseudoElement(PseudoElementNames.Placeholder)
            };
            box.Boxes.Remove(placeholderBox);

            CascadeApplyStyles(valueParser, placeholderBox, cssData, media, containerSizes);
            box.ResolvedPlaceholderStyle = placeholderBox;
        }

        /// <summary>
        /// Resolves <see cref="CssBox.ResolvedFirstLineStyle"/> for <paramref name="box"/>: gathers
        /// whichever stylesheet rules actually apply via a <c>*::first-line</c> selector (see
        /// <see cref="CssData.GetFirstLineStyleRules"/> - deliberately NOT the same <c>uaRules</c>/
        /// <c>authorRules</c> already computed above for <paramref name="box"/>'s own normal cascade,
        /// since the ordinary matcher those rely on always excludes first-line-suffixed selectors, to
        /// avoid ever applying first-line-only declarations directly to the real box), and - if any do -
        /// applies just those declarations, in the same UA-normal / author-normal / author-important /
        /// UA-important order <see cref="CascadeApplyStyles"/> itself uses, to a throwaway shadow
        /// <see cref="CssBox"/> seeded from <paramref name="box"/>'s own already-resolved style via
        /// <see cref="StyleCarrier.InheritStyle(StyleCarrier?, bool)"/>. Unlike the real cascade, <c>revert</c>/
        /// <c>revert-layer</c> targets aren't tracked here (accepted as an unlikely-to-matter
        /// simplification for what's already a narrow combination); everything else reuses the exact
        /// same declaration-application machinery as the real cascade. No inline-style handling either -
        /// inline style can never carry a <c>::first-line</c> suffix, so it plays no part here.
        /// </summary>
        private static void ResolveFirstLineStyle(CssValueParser valueParser, CssBox box, CssData cssData, MediaQueryContext media, ContainerQuerySizes? containerSizes = null)
        {
            // Cheap document-level check first: on the overwhelming majority of documents (no
            // ::first-line rule anywhere), this skips both candidate-gathering passes below entirely
            // instead of paying for two full selector walks just to learn the answer is "no rules".
            if (!cssData.HasFirstLineRules) return;

            // An element's box takes the style of the ::first-line of its element, the virtual child of the element cascade; a box with no element (an anonymous block) keeps the box cascade.
            if (ActiveElementCascade.Value is { } elementCascade && VerifySharedStyles.Value is null && box.HtmlTag?.Node is { } owner && elementCascade.CanStyle(box))
            {
                box.ResolvedFirstLineStyle = PseudoSubjectCarrier(elementCascade, box, owner, PseudoElementNames.FirstLine, seedVerticalAlign: true, documentSheets: false);
                return;
            }

            var firstLineUaRules = cssData.GetFirstLineStyleRules(media, box, userAgentOnly: true, containerSizes).ToList();
            var firstLineAuthorRules = cssData.GetFirstLineStyleRules(media, box, userAgentOnly: false, containerSizes).ToList();

            if (firstLineUaRules.Count == 0 && firstLineAuthorRules.Count == 0) return;

            var shadowBox = new CssBox(box, null);
            box.Boxes.Remove(shadowBox); // this is a detached resolution helper, never a real tree member
            shadowBox.InheritStyle(box);

            // vertical-align is CSS-spec Inherited: no (CSS 2.1 §10.8.1), so InheritStyle just above left
            // shadowBox.VerticalAlign at its own initial value (baseline) rather than box's own resolved
            // value - unlike every genuinely-inherited property above, which InheritStyle did carry over.
            // CssLayoutEngine.ApplyVerticalAlignment's ::first-line heuristic needs shadowBox seeded from
            // box's own value here so its firstLineStyle.VerticalAlign != ownerBox.VerticalAlign check only
            // fires when a ::first-line rule actually declares vertical-align, not merely because shadowBox
            // defaulted to baseline while box didn't.
            shadowBox.VerticalAlign = box.VerticalAlign;

            ApplyPseudoSubjectDeclarations(valueParser, shadowBox, firstLineUaRules, firstLineAuthorRules);

            box.ResolvedFirstLineStyle = shadowBox;
        }

        /// <summary>
        /// The declarations of the rules that name a pseudo-element with no box of its own (<c>::first-line</c>, <c>::selection</c>, <c>::highlight()</c>), applied to its style in the cascade's order -
        /// user-agent normal, author normal, author important, user-agent important - with the <c>var()</c> references resolved and <c>currentcolor</c> settled. <c>revert</c> reads no earlier origin here.
        /// </summary>
        internal static void ApplyPseudoSubjectDeclarations(CssValueParser valueParser, StyleCarrier target, List<IStyleRule> uaRules, List<IStyleRule> authorRules)
        {
            var pendingVarProperties = new PendingVarMap();
            AssignCssBlocks(valueParser, target, uaRules, importantPass: false, null, null, null, null, pendingVarProperties);
            AssignCssBlocks(valueParser, target, authorRules, importantPass: false, null, null, null, null, pendingVarProperties);
            AssignCssBlocks(valueParser, target, authorRules, importantPass: true, null, null, null, null, pendingVarProperties);
            AssignCssBlocks(valueParser, target, uaRules, importantPass: true, null, null, null, null, pendingVarProperties);
            ResolveDeferredVarProperties(valueParser, target, pendingVarProperties);
            CssUtils.ApplyCurrentColor(target, valueParser);
        }

        // The style of a pseudo-element with no box (::first-line, ::selection, ::highlight()) as its virtual child computes it, in a box that is its carrier: the layout and the painter read a style off a box.
        // Null when no rule names the pseudo-element for the element.
        private static CssBox? PseudoSubjectCarrier(ElementCascade cascade, CssBox ownerBox, PeachBrackets.Dom.Element element, string name, bool seedVerticalAlign, bool documentSheets)
        {
            if (cascade.StyleOfPseudoSubject(element, name, seedVerticalAlign, documentSheets) is not { } made)
                return null;

            var carrier = new CssBox(ownerBox, null);
            ownerBox.Boxes.Remove(carrier); // a detached resolution helper, never a real tree member
            carrier.AdoptComputedStyle(made.ComputedStyle);
            carrier.AdoptLogicalState(made);
            return carrier;
        }

        /// <summary>
        /// Resolves <see cref="CssBox.FirstLineInlineStyle"/> for an inline box under a block with a <c>::first-line</c> rule: its parent's first-line
        /// style (the block's, or an inline's own) stands in for the parent when it inherits, and the declarations that matched the box itself are
        /// applied over that, in the cascade's order. Only the box's own rules and style attribute apply: an animation does not, and
        /// <c>revert</c> reads no earlier origin here, as for <see cref="ResolveFirstLineStyle"/>.
        /// </summary>
        private static void ResolveFirstLineInlineStyle(CssValueParser valueParser, CssBox box, CssData cssData, MediaQueryContext media, ContainerQuerySizes? containerSizes)
        {
            box.FirstLineInlineStyle = null;

            // A formula is an atomic box: the first line of the block around it is not a line of what it holds.
            if (!cssData.HasFirstLineRules || box.ParentBox is not { } parent || parent is CssBoxMath) return;

            var parentStyle = parent.FirstLineInlineStyle ?? parent.ResolvedFirstLineStyle;
            if (parentStyle is null || box.IsOutOfFlow || box.DerivedStyle.ActualDisplay != Keywords.Inline) return;

            var shadowBox = new CssBox(box, null);
            box.Boxes.Remove(shadowBox); // a detached resolution helper, never a real tree member
            shadowBox.InheritStyle(parentStyle);

            // A run of text and an anonymous box are not elements: nothing matches them, they only inherit.
            if (box.HtmlTag is not null || box.IsPseudoElement)
            {
                var pendingVarProperties = new PendingVarMap();
                var uaRules = cssData.GetUserAgentStyleRules(media, box, containerSizes);
                var (authorNormal, authorImportant) = cssData.GetAuthorStyleRulesForCascade(media, box, containerSizes);

                IStyleRule? inlineRule = null;
                if (box.HtmlTag is { } tag && tag.HasAttribute("style") && (box.HtmlContainer?.StylePolicy is not { } shadowPolicy || shadowPolicy.AllowsStyleAttribute(tag.TryGetAttribute("style")!)))
                    inlineRule = valueParser.GetOrParseInlineStyleRule(tag.TryGetAttribute("style")!, box.HtmlContainer?.DocumentMode == DocumentMode.Quirks);

                AssignCssBlocks(valueParser, shadowBox, uaRules, importantPass: false, null, null, null, null, pendingVarProperties);
                if (box.HtmlTag is not null) TranslateAttributes(box.HtmlTag, shadowBox, valueParser);
                ApplyAuthorRulesInLayerBands(valueParser, shadowBox, authorNormal, importantPass: false, null, null, false, pendingVarProperties);
                if (inlineRule is not null)
                    AssignCssBlock(valueParser, shadowBox, inlineRule, importantPass: false, null, null, null, null, pendingVarProperties);
                ApplyAuthorRulesInLayerBands(valueParser, shadowBox, authorImportant, importantPass: true, null, null, false, pendingVarProperties);
                if (inlineRule is not null)
                    AssignCssBlock(valueParser, shadowBox, inlineRule, importantPass: true, null, null, null, null, pendingVarProperties);
                AssignCssBlocks(valueParser, shadowBox, uaRules, importantPass: true, null, null, null, null, pendingVarProperties);
                ResolveDeferredVarProperties(valueParser, shadowBox, pendingVarProperties);
                CssUtils.ApplyCurrentColor(shadowBox, valueParser);
            }

            box.FirstLineInlineStyle = shadowBox;
        }

        /// <summary>
        /// Collects the document's style sheets again from the tree as it is now (after a script added, took out or changed a <c>style</c> or <c>link</c> element), with what
        /// the load reads from them: the fonts, the page rules and the registries. The caller styles the boxes again with what this returns.
        /// </summary>
        internal async ValueTask<CssData> RecollectStyleSheetsAsync(HtmlContainerInt container)
        {
            var root = container.Root!;
            var cssData = await PrepareStyleSheetsAsync(root, container, await container.ScopeBaseDataAsync(), hasShadowTrees: false);
            var htmlBox = DomUtils.GetBoxByTagName(root, "html");
            container.RootWritingMode = htmlBox?.WritingMode.Value ?? WritingMode.HorizontalTb;
            if (htmlBox is not null && !container.Continuous)
            {
                var rootFontPt = htmlBox.GetEmHeight();
                if (container.PageLengthContext is not { } captured || Math.Abs(captured.RemPt - rootFontPt) > 0.001)
                    CascadeApplyPageStyles(container, root, cssData, rootFontPt: rootFontPt);
            }

            return cssData;
        }

        /// <summary>
        /// Collects the document's style sheets (and each shadow tree's) from the tree and everything that is read from them before a box is styled: the content security policy,
        /// the fonts, the page rules and the registries of <c>@property</c>, <c>@keyframes</c> and the like. The load runs it once; a script that changed the sheets runs it again.
        /// </summary>
        /// <param name="root">the root of the tree, in which the elements that hold the sheets are</param>
        /// <param name="htmlContainer">the document</param>
        /// <param name="cssData">the sheets the document starts from (the user agent's and the host's), not those it has collected</param>
        /// <param name="hasShadowTrees">whether some element of the tree has a shadow root</param>
        /// <returns>the starting sheets with the document's added</returns>
        internal async ValueTask<CssData> PrepareStyleSheetsAsync(CssBox root, HtmlContainerInt htmlContainer, CssData cssData, bool hasShadowTrees)
        {
            const bool cssDataChanged = false;

            // What a shadow tree's own style sheets are added to: the user agent's and the host's, not the document's author sheets, which do not reach into it.
            var scopeBaseData = cssData;
            var shadowRoots = hasShadowTrees ? ShadowTrees.Roots(root) : [];
            foreach (var shadowRoot in shadowRoots)
                shadowRoot.StyleData = scopeBaseData;

            htmlContainer.StylePolicy = FindContentSecurityPolicy(root);

            // PdfGenerateConfig.IgnoreAuthorStyleSheets (--no-author-style): skip collecting the
            // document's own <style>/<link> author sheets entirely, so only the UA default styles and
            // any caller-supplied cssData apply. Inline style="" attributes are unaffected (they're
            // applied later in CascadeApplyStyles, not here).
            if (!htmlContainer.IgnoreAuthorStyleSheets)
            {
                // Root is only assigned once this method returns, so the tree being built is handed to the container for the length of the
                // collection: a <link>/@import stylesheet resolves against the document's <base href>, not only the host's base address.
                htmlContainer.ParsingRoot = root;
                try
                {
                    using (EngineTelemetry.Source.StartActivity("css.collect"))
                        await PrefetchStylesheetsAsync(root, htmlContainer);
                    (cssData, _) = await CascadeParseStyles(root, htmlContainer, cssData, cssDataChanged);

                    // Each shadow tree's own <style> and <link> elements are its style sheets, collected from the tree as the DOM has it.
                    foreach (var shadowRoot in shadowRoots)
                        (shadowRoot.StyleData, _) = await CascadeParseStyles(shadowRoot.Root, htmlContainer, scopeBaseData, cssDataChanged: false);

                    // Constructed style sheets a script adopted come after the ones the tree holds.
                    if (root.AdoptedCss is { Count: > 0 } adoptedDocument)
                    {
                        cssData = cssData.Clone();
                        foreach (var text in adoptedDocument)
                            await _cssParser.ParseStyleSheet(cssData, text);
                    }

                    foreach (var shadowRoot in shadowRoots)
                    {
                        if (shadowRoot.Root.AdoptedCss is not { Count: > 0 } adopted)
                            continue;

                        var data = shadowRoot.StyleData!.Clone();
                        foreach (var text in adopted)
                            await _cssParser.ParseStyleSheet(data, text);

                        shadowRoot.StyleData = data;
                    }
                }
                finally
                {
                    htmlContainer.ParsingRoot = null;
                }
            }

            var mediaType = string.IsNullOrEmpty(htmlContainer.Media) ? "print" : htmlContainer.Media;
            var media = MediaQueryContext.FromContainer(htmlContainer, mediaType);

            // Every selector in the sheets, the ones written inside another rule (`.card { &:hover { } }`) as well as the top-level ones.
            var scanActivity = EngineTelemetry.Source.StartActivity("css.scan");
            var selectors = new List<string>();
            void CollectSelectors(IEnumerable<IRule> rules)
            {
                foreach (var rule in rules)
                {
                    if (rule is not IStyleRule styleRule)
                        continue;

                    selectors.Add(styleRule.SelectorText);
                    if (styleRule.NestedRules.Count > 0)
                        CollectSelectors(cssData.FlattenRules(styleRule.NestedRules));
                }
            }

            CollectSelectors(cssData.EnumerateRulesRecursive());
            foreach (var shadowData in shadowRoots.Select(shadow => shadow.StyleData!).Where(data => !ReferenceEquals(data, scopeBaseData)).Distinct())
                CollectSelectors(shadowData.EnumerateRulesRecursive());
            htmlContainer.PointerPseudoClassesInUse = selectors.Any(text =>
                text.Contains(":hover", StringComparison.OrdinalIgnoreCase) || text.Contains(":active", StringComparison.OrdinalIgnoreCase));
            htmlContainer.FocusPseudoClassesInUse = selectors.Any(text => text.Contains(":focus", StringComparison.OrdinalIgnoreCase));
            htmlContainer.FormStatePseudoClassesInUse = selectors.Any(text =>
                text.Contains(":checked", StringComparison.OrdinalIgnoreCase) || text.Contains(":disabled", StringComparison.OrdinalIgnoreCase)
                || text.Contains(":enabled", StringComparison.OrdinalIgnoreCase) || text.Contains(":required", StringComparison.OrdinalIgnoreCase)
                || text.Contains(":optional", StringComparison.OrdinalIgnoreCase) || text.Contains(":read-only", StringComparison.OrdinalIgnoreCase)
                || text.Contains(":read-write", StringComparison.OrdinalIgnoreCase));
            scanActivity?.Dispose();

            var cssValueParser = new CssValueParser(htmlContainer.RenderContext);

            // The tree is not the container's Root yet; expose it so a <base href> is part of the document base the inline sheets' fonts resolve against.
            htmlContainer.ParsingRoot = root;
            Uri? documentBaseUri;
            try
            {
                documentBaseUri = htmlContainer.DocumentBaseUri;
            }
            finally
            {
                htmlContainer.ParsingRoot = null;
            }

            using (EngineTelemetry.Source.StartActivity("fonts"))
            {
                await CascadeApplyStyleFonts(cssData, htmlContainer.RenderContext, htmlContainer.SynchronousOnly, documentBaseUri);

                // A face a shadow tree's sheet declares is the document's: font families are not scoped.
                foreach (var shadowData in shadowRoots.Select(shadow => shadow.StyleData!).Where(data => !ReferenceEquals(data, scopeBaseData)).Distinct())
                    await CascadeApplyStyleFonts(shadowData, htmlContainer.RenderContext, htmlContainer.SynchronousOnly, documentBaseUri);
            }

            // Screen media has no pages: @page (size, margins, borders, named pages, margin boxes) only describes a page box, which a
            // continuous surface does not have, and browsers ignore it there. The container keeps no page rules, so every page
            // lookup falls back to the geometry the host configured.
            if (!htmlContainer.Continuous)
            {
                CascadeApplyPageStyles(htmlContainer, root, cssData);
                htmlContainer.PageRules = [.. cssData.EnumerateRulesRecursive().OfType<PageRule>()];
            }

            // Collect @property registrations before the cascade runs — InheritStyle (step 2) and var()
            // resolution both consult the registry. (Shared with the standalone-SVG loader via BuildRegistry.)
            htmlContainer.RegisteredProperties = RegisteredProperty.BuildRegistry(cssData, cssValueParser);

            // Collect @font-palette-values registrations (consulted when resolving font-palette:<dashed-ident>).
            htmlContainer.FontPaletteValues = RegisteredFontPalette.BuildRegistry(cssData, cssValueParser);

            // Collect @keyframes (read by AnimationApplier mid-cascade); nothing consults them unless animations
            // are being sampled, so a document pays nothing for them otherwise.
            htmlContainer.Keyframes = htmlContainer.AnimationProgress is not null || htmlContainer.AnimationsEnabled
                ? RegisteredKeyframes.BuildRegistry(cssData, media)
                : [with(StringComparer.Ordinal)];
            htmlContainer.KeyframesUseRevert = htmlContainer.Keyframes.Values.Any(set => set.UsesRevert);

            // Collect @counter-style rules (consulted when formatting a counter()/list marker).
            htmlContainer.CounterStyles = CounterStyles.CounterStyleRegistry.BuildRegistry(cssData);

            // Collect @font-feature-values registrations (consulted when resolving font-variant-alternates
            // functions like styleset(<ident>)).
            htmlContainer.FontFeatureValues = RegisteredFontFeatureValues.BuildRegistry(cssData);

            // What a shadow tree's sheets register is the document's: @property, @keyframes and the like are not scoped. A name the document registers keeps its
            // own definition. (@counter-style is not merged: see the accepted gap.)
            foreach (var shadowData in shadowRoots.Select(shadow => shadow.StyleData!).Where(data => !ReferenceEquals(data, scopeBaseData)).Distinct())
            {
                htmlContainer.RegisteredProperties = MergeRegistry(htmlContainer.RegisteredProperties, RegisteredProperty.BuildRegistry(shadowData, cssValueParser));
                htmlContainer.FontPaletteValues = MergeRegistry(htmlContainer.FontPaletteValues, RegisteredFontPalette.BuildRegistry(shadowData, cssValueParser));
                htmlContainer.FontFeatureValues = MergeRegistry(htmlContainer.FontFeatureValues, RegisteredFontFeatureValues.BuildRegistry(shadowData));
                if (htmlContainer.AnimationProgress is not null || htmlContainer.AnimationsEnabled)
                    htmlContainer.Keyframes = MergeRegistry(htmlContainer.Keyframes, RegisteredKeyframes.BuildRegistry(shadowData, media));
            }

            htmlContainer.KeyframesUseRevert = htmlContainer.Keyframes.Values.Any(set => set.UsesRevert);

            return cssData;
        }

        /// <summary>
        /// Cascades <paramref name="box"/> and everything under it again, against the document's style sheets, as it stands in the tree now. A
        /// structural edit (splitting a paragraph, joining two) changes which structural selectors (<c>:first-child</c>, <c>:last-child</c>,
        /// <c>:nth-child()</c>, sibling combinators) match the boxes around it, and a box copied from another only has the style the other had.
        /// The edit has changed the DOM with the boxes (see <c>TextEditor</c>), so an element's box takes its style from its element as it does when the document loads.
        /// </summary>
        /// <returns>false, with nothing changed, when the document keeps no style sheets to cascade against</returns>
        internal static bool RecascadeSubtree(HtmlContainerInt container, CssBox box)
        {
            if (container.CssData is not { } cssData) return false;

            var media = MediaQueryContext.FromContainer(container, container.Media);
            var valueParser = new CssValueParser(container.RenderContext);
            CascadeApplyStyles(valueParser, box, cssData, media);
            return true;
        }

        /// <summary>
        /// Makes the boxes under <paramref name="owner"/> again from the DOM the document is made from, by the passes the load runs, run over them alone. What is above
        /// and beside them is as it was: the caller has checked that nothing there reads what they are (see <c>HtmlDocument.TryApplyChangesAsync</c>).
        /// </summary>
        /// <param name="container">the document</param>
        /// <param name="owner">the box of the element, whose children are made again</param>
        /// <param name="firstOrdinal">the source ordinal the first element under it takes</param>
        /// <returns>how many elements are under it now; the caller renumbers what follows</returns>
        internal async ValueTask<int> RebuildContentsAsync(HtmlContainerInt container, CssBox owner, int firstOrdinal)
        {
            var cssData = container.CssData!;
            var media = MediaQueryContext.FromContainer(container, container.Media);
            var valueParser = new CssValueParser(container.RenderContext);
            var sizes = container.PreviousPassContainerSizes;

            owner.Boxes.Clear();
            container.BuildContentsFromSource(owner.HtmlTag!.Node!, owner);

            var next = new[] { firstOrdinal };
            foreach (var child in owner.Boxes)
            {
                NumberElements(child, next);
                SeedTextAreaValues(child);
            }

            // A shadow tree in what is made has the style sheets of its own tree, collected as the load collects them, and is flattened before anything is styled.
            var shadowRoots = ShadowTrees.Roots(owner);
            if (shadowRoots.Count > 0)
            {
                var scopeBase = await container.ScopeBaseDataAsync();
                foreach (var shadowRoot in shadowRoots)
                    shadowRoot.StyleData = scopeBase;

                foreach (var shadowRoot in shadowRoots)
                {
                    (shadowRoot.StyleData, _) = await CascadeParseStyles(shadowRoot.Root, container, scopeBase, cssDataChanged: false);
                    if (shadowRoot.Root.AdoptedCss is { Count: > 0 } adopted)
                    {
                        var data = shadowRoot.StyleData!.Clone();
                        foreach (var text in adopted)
                            await _cssParser.ParseStyleSheet(data, text);

                        shadowRoot.StyleData = data;
                    }
                }

                var documentBaseUri = container.DocumentBaseUri;
                foreach (var shadowData in shadowRoots.Select(shadow => shadow.StyleData!).Where(data => !ReferenceEquals(data, scopeBase)).Distinct())
                {
                    await CascadeApplyStyleFonts(shadowData, container.RenderContext, container.SynchronousOnly, documentBaseUri);
                    container.RegisteredProperties = MergeRegistry(container.RegisteredProperties, RegisteredProperty.BuildRegistry(shadowData, valueParser));
                    container.FontPaletteValues = MergeRegistry(container.FontPaletteValues, RegisteredFontPalette.BuildRegistry(shadowData, valueParser));
                    container.FontFeatureValues = MergeRegistry(container.FontFeatureValues, RegisteredFontFeatureValues.BuildRegistry(shadowData));
                    if (container.AnimationProgress is not null || container.AnimationsEnabled)
                        container.Keyframes = MergeRegistry(container.Keyframes, RegisteredKeyframes.BuildRegistry(shadowData, media));
                }

                ShadowTrees.Flatten(owner);
            }

            foreach (var child in owner.Boxes.ToArray())
                ResolveAutoDirectionality(child);

            // The shells of what was here are the caller's to have taken out of the list; the ones recorded from here are lifted as the load lifts them.
            var shellsBefore = container.DisplayContentsShells.Count;
            foreach (var child in owner.Boxes.ToArray())
                CascadeApplyStyles(valueParser, child, cssData, media, sizes, container.DisplayContentsShells, null, cssData);

            EnsureListItemMarkers(valueParser, owner, cssData, media, sizes);
            CssBidiParagraphResolver.AssignBidiLevels(owner);
            FlattenDisplayContents(container.DisplayContentsShells.Skip(shellsBefore).ToList(), valueParser);
            RunCorrectionPasses(owner);

            // The page floats are found again over the tree, as nothing about one is kept but where it is.
            container.PageFloats.Clear();
            if (container.Root is { } documentRoot)
                CollectPageFloats(documentRoot, container);

            return next[0] - firstOrdinal;
        }

        // The passes that make the boxes of the load right, in the order the load runs them, over the children of one box.
        private static void RunCorrectionPasses(CssBox owner)
        {
            SkipHiddenContents(owner);
            CorrectTextBoxes(owner);
            WrapDetailsContents(owner);
            CorrectReplacedElementBoxes(owner);
            CorrectLineBreaksBlocks(owner);
            CorrectInlineBoxesParent(owner);
            CorrectAbsolutelyPositionedInlineElements(owner);
            CorrectBlockInsideInline(owner);
            CorrectInlineBoxesParent(owner);
            CollapseWhitespaceAcrossInlineBoundaries(owner);
            CorrectAnonymousTables(owner);
            HoistNestedColumnSpanners(owner);
            CorrectForeignObjectContent(owner);
            CorrectMathTokenContent(owner);
        }

        /// <summary>
        /// Makes the boxes of children an element was given among the ones its box holds, and styles them, leaving what is there as it is. The caller has checked that the ones that
        /// are there are block-level boxes of elements that no rule that depends on position (<c>CssData.SiblingRulesMayReach</c>) can match, so the new boxes cannot change how they are
        /// styled or arranged, and that the new ones hold no shadow tree.
        /// </summary>
        /// <param name="container">the document</param>
        /// <param name="owner">the box of the element, which holds the boxes that are there and, at the end, those just built</param>
        /// <param name="oldCount">how many boxes it held before the new ones</param>
        /// <param name="insertAt">where among those the new ones go</param>
        /// <param name="firstOrdinal">the source ordinal of the first element in the new boxes</param>
        /// <param name="expected">how many elements the DOM has in the new boxes, which the numbering must come to</param>
        /// <returns>how many elements are in the new boxes, or -1 when they are not of a kind that can be put among the others (the owner is then as it was before them)</returns>
        internal int InsertContents(HtmlContainerInt container, CssBox owner, int oldCount, int insertAt, int firstOrdinal, int expected)
        {
            var cssData = container.CssData!;
            var media = MediaQueryContext.FromContainer(container, container.Media);
            var valueParser = new CssValueParser(container.RenderContext);
            var sizes = container.PreviousPassContainerSizes;

            var all = owner.Boxes.ToList();
            var oldBoxes = all.GetRange(0, oldCount);

            // White space between the new elements makes boxes the passes drop between blocks; where it is kept it is not dropped, and that is another case.
            var collapses = owner.WhiteSpaceCollapse.Value == PeachBrackets.Css.WhiteSpaceCollapse.Collapse;
            var added = all.GetRange(oldCount, all.Count - oldCount);
            if (collapses)
                added.RemoveAll(box => box.HtmlTag is null && string.IsNullOrWhiteSpace(box.Text) && box.Boxes.Count == 0);

            // In the place they go, so that a rule that looks at what is before an element reads it from its parent.
            void Place(IReadOnlyList<CssBox> middle)
            {
                owner.Boxes.Clear();
                owner.Boxes.AddRange(oldBoxes.GetRange(0, insertAt));
                owner.Boxes.AddRange(middle);
                owner.Boxes.AddRange(oldBoxes.GetRange(insertAt, oldBoxes.Count - insertAt));
            }

            int Refuse()
            {
                foreach (var box in added)
                {
                    if (box.HtmlTag?.Node is { } node && ReferenceEquals(node.PrimaryBox, box))
                        node.PrimaryBox = null;
                }

                owner.Boxes.Clear();
                owner.Boxes.AddRange(oldBoxes);
                return -1;
            }

            if (added.Count == 0 || added.Any(box => box.HtmlTag is null || ShadowTrees.Roots(box).Count > 0))
                return Refuse();

            var next = new[] { firstOrdinal };
            foreach (var box in added)
            {
                NumberElements(box, next);
                SeedTextAreaValues(box);
            }

            if (next[0] - firstOrdinal != expected)
                return Refuse();

            foreach (var box in added.ToArray())
                ResolveAutoDirectionality(box);

            Place(added);
            var shellsBefore = container.DisplayContentsShells.Count;
            foreach (var box in added)
                CascadeApplyStyles(valueParser, box, cssData, media, sizes, container.DisplayContentsShells, null, cssData);

            // Among the others as a block-level box, the way they stand: an inline-level one would run into the text around it or need a block made around it, and a shell is lifted
            // into the owner's own children.
            if (container.DisplayContentsShells.Count != shellsBefore || added.Any(box => box.IsInline || box.IsDisplayContentsShell || box.IsPseudoElement || box.DerivedStyle.ActualDisplay == Keywords.ListItem))
            {
                container.DisplayContentsShells.RemoveRange(shellsBefore, container.DisplayContentsShells.Count - shellsBefore);
                return Refuse();
            }

            // The passes run over the new boxes alone, as they do over everything in the load: the owner holds only them while they do.
            owner.Boxes.Clear();
            owner.Boxes.AddRange(added);
            EnsureListItemMarkers(valueParser, owner, cssData, media, sizes);
            CssBidiParagraphResolver.AssignBidiLevels(owner);
            RunCorrectionPasses(owner);
            Place(owner.Boxes.ToList());

            container.PageFloats.Clear();
            if (container.Root is { } documentRoot)
                CollectPageFloats(documentRoot, container);

            return next[0] - firstOrdinal;
        }

        /// <summary>
        /// Cascades <paramref name="box"/> and everything under it again for a change of the interaction state, against the sizes the last layout
        /// pass left the size containers at. Matching adds no pseudo-element box and marks no element: the caller has already checked that the
        /// change does not call for one (see <see cref="CssData.CompareStatefulMatches"/>).
        /// </summary>
        /// <param name="container">the document</param>
        /// <param name="box">the box to cascade again, with everything under it</param>
        /// <param name="onElements">whether the boxes of elements take their style from the element cascade (when the switch is on), which matches the DOM, the host's attribute changes and the interaction state of the
        /// document: the cascade for the state the document is in. False cascades the boxes, which match the tags as they are: for a cascade run under a state the tags were set to.</param>
        /// <param name="attributes">attribute changes to match the elements under, over the host's: what an edit about to be written to the tags will say</param>
        internal static void RecascadeForState(HtmlContainerInt container, CssBox box, bool onElements = false, IReadOnlyDictionary<PeachBrackets.Dom.Element, Dictionary<string, string?>>? attributes = null)
        {
            var cssData = container.CssData!;
            var media = MediaQueryContext.FromContainer(container, container.Media);
            var valueParser = new CssValueParser(container.RenderContext);
            var sizes = container.PreviousPassContainerSizes;
            // Matching finds the pseudo-elements the boxes have but makes no box of them: the load made them. The cascade of a box goes on to its children, so each is told.
            var told = new List<CssBox>();
            void Tell(CssBox each)
            {
                if (each.PseudoMatch is null)
                {
                    each.PseudoMatch = new PseudoMatchSink { CreateBoxes = false };
                    told.Add(each);
                }

                foreach (var child in each.Boxes)
                    Tell(child);
            }

            Tell(box);
            // The caller runs this under the state it wants matched (the attributes of the tags as they were, then as they are; the interaction state), which is the boxes' own: the element cascade matches
            // the DOM, so these restyles stay on the box cascade until the stored baseline is replaced by a comparison of element styles.
            var savedUse = UseElementCascade.Value;
            var savedExtra = ExtraMatchingOverrides.Value;
            if (!onElements)
                UseElementCascade.Value = false;

            ExtraMatchingOverrides.Value = attributes;
            try
            {
                CascadeApplyStyles(valueParser, box, cssData, media, sizes);
            }
            finally
            {
                UseElementCascade.Value = savedUse;
                ExtraMatchingOverrides.Value = savedExtra;
                foreach (var each in told)
                    each.PseudoMatch = null;
            }
        }

        /// <summary>
        /// Resolves the generated content under <paramref name="scope"/> again, after the boxes before it changed: forgets the counter values and quote
        /// depths of everything under it and gives each list marker and <c>::before</c>/<c>::after</c> its text and words anew. A structural edit
        /// (splitting a paragraph or list item, joining two) renumbers the counters and shifts the quote nesting that follows it.
        /// </summary>
        internal static void RefreshGeneratedContent(CssBox scope)
        {
            ResetState(scope);
            Refresh(scope);

            static void ResetState(CssBox box)
            {
                box.ResetTreeShapeState();
                foreach (var child in box.Boxes) ResetState(child);
            }

            static void Refresh(CssBox box)
            {
                foreach (var child in box.Boxes.ToArray())
                {
                    if (child is CssBoxMarker || child.IsBeforePseudoElement || child.IsAfterPseudoElement)
                    {
                        CssContentEngine.ApplyContent(child);
                        CssBidiParagraphResolver.ResolveOwnTextAsParagraph(child);
                        if (child is CssBoxMarker marker) marker.ResolveDefaultContent();
                        if (!string.IsNullOrEmpty(child.Text)) child.ParseToWords();
                    }

                    // The load does not go into a box that has text (CorrectTextBoxes parses it into words and stops): a generated list item's own marker is not given its
                    // content there, and is not here.
                    if (child.Text is null)
                        Refresh(child);
                }
            }
        }

        /// <summary>
        /// The style a box's text takes while selected: the <c>::selection</c> rules of the element it sits in, cascaded into a detached box the
        /// way <see cref="ResolveFirstLineStyle"/> does it, seeded from the element's own style so an undeclared property reads as the element's.
        /// An element with no rule of its own takes its nearest ancestor's selection style. Resolved the first time a painter asks, so the
        /// cost falls only on documents that show a selection; null when no rule applies to the element or any ancestor.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Not modelled: CSS Pseudo-Elements 4 §3.2's inheritance of a declared property through an intermediate element that has rules of its
        /// own (the grandparent's selection <c>color</c> is lost on a child whose parent only sets a background).
        /// </para>
        /// <para>
        /// Unlike <c>::first-line</c> this never changes a measurement: the painter reads only <c>color</c> and <c>background-color</c> from the
        /// result, so a selection can never move text. (<c>text-decoration</c>, <c>text-shadow</c> and the stroke properties of the highlight
        /// pseudo-elements are not painted yet.)
        /// </para>
        /// </remarks>
        internal static CssBox? ResolveSelectionStyle(HtmlContainerInt container, CssBox box) =>
            ResolveHighlightStyle(container, box, PseudoElementNames.Selection);

        /// <summary>
        /// <see cref="ResolveSelectionStyle"/> for any highlight pseudo-element: <paramref name="pseudoName"/> is <c>selection</c>,
        /// <c>highlight(name)</c>, <c>spelling-error</c>, <c>grammar-error</c> or <c>target-text</c>, as the selector names it.
        /// </summary>
        internal static CssBox? ResolveHighlightStyle(HtmlContainerInt container, CssBox box, string pseudoName)
        {
            // Text is held by anonymous boxes; the rules belong to the element they are in.
            var element = box;
            while (element.HtmlTag is null && element.ParentBox is { } parent)
                element = parent;

            var isSelection = pseudoName == PseudoElementNames.Selection;
            if (isSelection)
            {
                if (element.SelectionStyleProcessed)
                    return element.ResolvedSelectionStyle;

                element.SelectionStyleProcessed = true;
            }
            else
            {
                if (element.HighlightStyles.TryGetValue(pseudoName, out var cached))
                    return cached;

                element.HighlightStyles[pseudoName] = null;
            }

            CssBox? Store(CssBox? style)
            {
                if (isSelection) element.ResolvedSelectionStyle = style;
                else element.HighlightStyles[pseudoName] = style;

                return style;
            }

            var inherited = element.ParentBox is { } parentBox ? ResolveHighlightStyle(container, parentBox, pseudoName) : null;

            var cssData = container.CssData;
            if (cssData is null || !cssData.HasSelectionRules)
                return Store(inherited);

            var media = MediaQueryContext.FromContainer(container, container.Media);
            var valueParser = new CssValueParser(container.RenderContext);
            CssBox? shadowBox;
            if (HighlightOnElement(container, element, pseudoName, media, out var onElement))
            {
                // The ::selection (::highlight()) virtual child of the element computed the style.
                if (onElement is null)
                    return Store(inherited);

                shadowBox = onElement;
            }
            else
            {
                var uaRules = cssData.GetSelectionStyleRules(media, element, userAgentOnly: true, pseudoName).ToList();
                var authorRules = cssData.GetSelectionStyleRules(media, element, userAgentOnly: false, pseudoName).ToList();
                if (uaRules.Count == 0 && authorRules.Count == 0)
                    return Store(inherited);

                shadowBox = new CssBox(element, null);
                element.Boxes.Remove(shadowBox); // a detached resolution helper, never a real tree member
                // Seeded from the element's own style: a property the rules do not declare then reads as the element's own (so the text colour
                // stays the element's unless a rule changes it). The style's ParentBox is the element, which is what the painter compares against.
                shadowBox.InheritStyle(element);

                ApplyPseudoSubjectDeclarations(valueParser, shadowBox, uaRules, authorRules);
            }

            // A highlight inherits from its parent's highlight (CSS Pseudo-Elements 4 section 3.2), not only from its own element: an inherited property
            // the ancestor's rules declared, and these rules did not, takes the ancestor's value. "Declared" is read as "differs from the element's own".
            if (inherited is { ParentBox: { } ancestorElement })
            {
                if (shadowBox.ActualColor.Equals(element.ActualColor) && !inherited.ActualColor.Equals(ancestorElement.ActualColor))
                    CssUtils.SetPropertyValue(valueParser, shadowBox, PropertyNames.Color, inherited.Color);

                if (string.Equals(shadowBox.TextShadow, element.TextShadow, StringComparison.Ordinal)
                    && !string.Equals(inherited.TextShadow, ancestorElement.TextShadow, StringComparison.Ordinal))
                    CssUtils.SetPropertyValue(valueParser, shadowBox, PropertyNames.TextShadow, inherited.TextShadow);
            }

            return Store(shadowBox);
        }

        // Resolves a highlight pseudo-element of an element's box through the element cascade: true when it did (the carrier is null when no rule names the pseudo-element for the element), false when the box
        // has to be cascaded as before (no element behind it, or a document the element cascade does not style).
        private static bool HighlightOnElement(HtmlContainerInt container, CssBox elementBox, string pseudoName, MediaQueryContext media, out CssBox? carrier)
        {
            carrier = null;
            if (!(UseElementCascade.Value ?? ElementCascadeByDefault) || VerifySharedStyles.Value is not null || elementBox.HtmlTag?.Node is not { } element)
                return false;

            var cascade = new ElementCascade(container, new CssValueParser(container.RenderContext), container.CssData!, media, null);
            if (!cascade.CanStyle(elementBox))
                return false;

            var savedDirection = PeachBrackets.Dom.Element.ResolveDirectionForMatching;
            var savedOverrides = PeachBrackets.Dom.Element.MatchingOverrides;
            PeachBrackets.Dom.Element.ResolveDirectionForMatching = true;
            PeachBrackets.Dom.Element.MatchingOverrides = MatchingOverridesOf(container);
            try
            {
                // The element is inherited from as the box has it now, not as its element computed to.
                cascade.SeedAncestorsOf(elementBox, includeSelf: true);
                carrier = PseudoSubjectCarrier(cascade, elementBox, element, pseudoName, seedVerticalAlign: false, documentSheets: true);
                return true;
            }
            finally
            {
                PeachBrackets.Dom.Element.ResolveDirectionForMatching = savedDirection;
                PeachBrackets.Dom.Element.MatchingOverrides = savedOverrides;
            }
        }

        /// <summary>
        /// Ensures every box whose <c>Display</c> resolves to <c>list-item</c> has a synthesized
        /// <c>::marker</c> child, per CSS2.1 12.5.1 / CSS Lists Level 3 - marker generation is driven
        /// by the *computed* <c>Display</c> value, not by any particular selector or tag. The common
        /// <c>&lt;li&gt;</c> case already gets one during <see cref="CascadeApplyStyles"/> above (via
        /// the UA stylesheet's <c>li::marker</c> rule's selector-match-time synthesis in
        /// <see cref="CssData.DoesSelectorMatch(Css.CompoundSelector, ICssDomNode?)"/>) - this only needs to
        /// cover elements that reach <c>Display: list-item</c> WITHOUT that selector matching (e.g.
        /// <c>div { display: list-item }</c>), since selector matching can't key off a computed
        /// <c>Display</c> value (it isn't resolved yet at match time within a cascade pass). Must run
        /// after <see cref="CascadeApplyStyles"/> (so <c>Display</c> is resolved) and before
        /// <see cref="CorrectTextBoxes"/> (so the new box's content gets resolved by that same pass,
        /// same as every other marker box).
        /// </summary>
        private static void EnsureListItemMarkers(CssValueParser valueParser, CssBox box, CssData cssData, MediaQueryContext media, ContainerQuerySizes? containerSizes = null)
        {
            if (box.DerivedStyle.ActualDisplay == Keywords.ListItem && !box.Boxes.Any(b => b.IsMarkerPseudoElement))
            {
                var markerBox = new CssBoxMarker(box) { PseudoSource = box.HtmlTag?.Node?.AddPseudoElement(PseudoElementNames.Marker) };
                box.Boxes.Remove(markerBox);
                box.Boxes.Insert(0, markerBox);
                // No InheritStyle() call here: CascadeApplyStyles below unconditionally re-defaults
                // (its own step 1) and re-inherits (step 2, box.InheritStyle()) as soon as it starts, so
                // a pre-emptive inherit here would just be immediately discarded and redone.
                CascadeApplyStyles(valueParser, markerBox, cssData, media, containerSizes);
            }

            foreach (var childBox in box.Boxes.ToArray())
            {
                if (!childBox.IsMarkerPseudoElement)
                {
                    EnsureListItemMarkers(valueParser, childBox, cssData, media, containerSizes);
                }
            }
        }

        /// <summary>
        /// Synthesizes a <c>::first-letter</c> pseudo-element for every box flagged by
        /// <see cref="CssBox.MatchesFirstLetterSelector"/> during <see cref="CascadeApplyStyles"/>
        /// above, by splitting the first letter (CSS1 §1.2: including any immediately-preceding
        /// punctuation) off the box's first real text-bearing descendant. Must run after
        /// <see cref="CascadeApplyStyles"/> (so descendant <c>Display</c> values are resolved - needed
        /// to correctly stop at block-level boundaries) and before <see cref="CorrectTextBoxes"/> (so
        /// the new box's content gets word-parsed by that same pass, like every other pseudo-element).
        /// Unlike <c>::before</c>/<c>::after</c>/<c>::marker</c> (synthesized as a new child of the
        /// matched element itself, inline within <c>CascadeApplyStyles</c>' own per-box processing),
        /// the split point here is a descendant text box possibly several inline levels below the
        /// matched element - see <see cref="CssBox.MatchesFirstLetterSelector"/>'s doc comment for why
        /// that forces this into a separate, later pass instead.
        /// </summary>
        private static void ApplyFirstLetterPseudoElements(CssValueParser valueParser, CssBox box, CssData cssData, MediaQueryContext media, ContainerQuerySizes? containerSizes = null)
        {
            // A display:contents element is not a block container, so ::first-letter has no effect on it
            // (css-pseudo-4 §2.2); an ancestor block's own ::first-letter still reaches into its text.
            if (box.MatchesFirstLetterSelector && !box.FirstLetterProcessed && !box.IsDisplayContentsShell)
            {
                box.FirstLetterProcessed = true;

                var textBox = FindFirstLetterTargetTextBox(box);
                if (textBox != null)
                {
                    SplitFirstLetter(valueParser, cssData, media, box, textBox, containerSizes);
                }
            }

            foreach (var childBox in box.Boxes.ToArray())
            {
                if (!childBox.IsFirstLetterPseudoElement)
                {
                    ApplyFirstLetterPseudoElements(valueParser, childBox, cssData, media, containerSizes);
                }
            }
        }

        /// <summary>
        /// Implements css-gcpm-3's <c>float: footnote</c>: every inline-level box with a computed
        /// <c>float: footnote</c> is pulled out of the box tree entirely and replaced, at its own
        /// position, with a synthesized <see cref="CssBoxFootnoteCall"/> - the in-flow numbered
        /// reference. The detached box itself becomes the footnote's body, with a synthesized
        /// <see cref="CssBoxFootnoteMarker"/> inserted as its own first child; both new boxes are
        /// registered on <see cref="HtmlContainerInt.FootnoteCalls"/> for the per-page numbering/
        /// reservation step layout runs later (see <c>HtmlContainerInt.ResolveFootnotesForThisAttempt</c>).
        /// </summary>
        /// <remarks>
        /// <para>
        /// <b>Any source that is a box at all qualifies</b> (<see cref="IsFootnoteSource"/>): the dominant
        /// real case is a <c>&lt;sup&gt;</c>/<c>&lt;span&gt;</c> reference inside running text, but a
        /// block-level element works too. css-gcpm-3 §2.2 replaces the element with a
        /// <c>::footnote-call</c> whatever its own <c>display</c> was, and the call is inline by default, so
        /// a block-level source among block siblings leaves the inline call needing an anonymous block box
        /// around it (<see href="https://www.w3.org/TR/CSS21/visuren.html#anonymous-block-level">CSS 2.1
        /// §9.2.1.1</see>) - <see cref="LocateCall"/> gives it one, or joins the run beside it.
        /// </para>
        /// <para>
        /// <b>A qualifying box's own descendants are never recursed into</b> once it is detached (the
        /// <c>continue</c> below) - this is also what makes a nested <c>float: footnote</c> (one footnote
        /// body containing another) inert rather than a crash: nothing ever walks into an already-detached
        /// body looking for more footnotes, so a nested one simply renders as ordinary content in place
        /// (never floated - <see cref="CssBox.IsFloated"/>/<see cref="CssBox.IsPageFloated"/> never
        /// recognize <see cref="Floating.Footnote"/> - and never blockified, per
        /// <see cref="DerivedStyle.ActualDisplay"/>'s own exclusion).
        /// </para>
        /// <para>
        /// <b>Never descends into an inline <c>&lt;svg&gt;</c>/<c>&lt;math&gt;</c> subtree</b> (<see cref="CssBoxSvg"/>/
        /// <see cref="CssBoxMath"/>), same as every other tree-restructuring pass in this file: a
        /// <c>float: footnote</c> declared on foreign content inside a <c>&lt;foreignObject&gt;</c> is left
        /// exactly where it is, rendered as ordinary in-place content rather than detached to the page's
        /// footnote area - detaching it would relocate content the SVG/MathML source declared into
        /// ordinary page flow, with no single correct answer for whether it should keep matching selectors
        /// as foreign content or as HTML from then on. See issue #1507.
        /// </para>
        /// </remarks>
        private static void DetachFootnoteBodies(CssBox box, HtmlContainerInt htmlContainer, CssValueParser valueParser, CssData cssData, MediaQueryContext media, ContainerQuerySizes? containerSizes)
        {
            // Inline <svg>/<math> are foreign content: their descendants are read directly by
            // SvgTreeBuilder/MathTreeBuilder and are never laid out as HTML boxes, so HTML box-tree
            // normalization must not descend into (and restructure) them - the same guard every other
            // pass in this file has (see CssBoxSvg / issue #159). This one specifically also sidesteps a
            // harder question a detach-and-relocate would otherwise raise: css-gcpm-3's footnote area is
            // ordinary page content, not part of the SVG/MathML scene the source was declared in, so
            // there's no single correct answer for whether the relocated body should keep matching as
            // foreign content or as HTML - simplest and most consistent with every sibling pass here is to
            // leave a float: footnote declared inside foreign content alone, same as IsFootnoteSource
            // already excludes other contexts (table header/footer, absolutely positioned) where floating
            // it out doesn't cleanly apply. See issue #1507.
            if (box is CssBoxSvg or CssBoxMath) return;

            foreach (var child in box.Boxes.ToArray())
            {
                if (IsFootnoteSource(child))
                {
                    DetachOneFootnoteBody(box, child, htmlContainer, valueParser, cssData, media, containerSizes);
                    continue;
                }

                DetachFootnoteBodies(child, htmlContainer, valueParser, cssData, media, containerSizes);
            }
        }

        /// <summary>
        /// Depth-first walk collecting every css-page-floats box (<c>float: top/bottom/top-bottom/snap</c>)
        /// into <see cref="HtmlContainerInt.PageFloats"/>, in document order - the discovery list
        /// <c>HtmlContainerInt.ResolvePageFloatsForThisAttempt</c> reads once layout has run. Unlike
        /// <see cref="DetachFootnoteBodies"/>, nothing here rewrites the tree: a page float has no numbered
        /// call to leave behind, so it stays exactly where the parser put it and this only records where
        /// it is.
        /// </summary>
        private static void CollectPageFloats(CssBox box, HtmlContainerInt htmlContainer)
        {
            foreach (var child in box.Boxes)
            {
                if (child.IsPageFloated)
                {
                    htmlContainer.PageFloats.Add(child);
                }

                CollectPageFloats(child, htmlContainer);
            }
        }

        /// <summary>
        /// Whether <paramref name="box"/> is a footnote source: <c>float: footnote</c> on a box that is
        /// rendered at all and is not held out of the flow or inside a table's repeated header/footer.
        /// </summary>
        /// <remarks>
        /// <c>display: none</c> generates no box, and an absolutely positioned or <c>position: running()</c>
        /// box computes <c>float</c> to <c>none</c> (CSS 2.1 §9.7), so none of them is a footnote. A
        /// table-internal display (a row, a cell...) cannot hold the inline call that would replace it. A
        /// repeated <c>&lt;thead&gt;</c>/<c>&lt;tfoot&gt;</c> is laid out once and translated onto each page,
        /// so a call inside one has no single page of its own to resolve a note against (see the
        /// <c>footnote-inside-table-cell-flex-grid-item</c> accepted gap); it is left as ordinary content.
        /// </remarks>
        private static bool IsFootnoteSource(CssBox box)
        {
            if (box.Float.Value != Floating.Footnote) return false;
            if (box.DerivedStyle.ActualDisplay == Keywords.None) return false;
            if (box.IsAbsolutelyPositioned || box.IsRunningPositioned) return false;

            if (box.DerivedStyle.ActualDisplay is Keywords.TableRow or Keywords.TableCell or Keywords.TableRowGroup
                or Keywords.TableHeaderGroup or Keywords.TableFooterGroup or Keywords.TableColumn
                or Keywords.TableColumnGroup or Keywords.TableCaption)
            {
                return false;
            }

            for (var ancestor = box.ParentBox; ancestor is not null; ancestor = ancestor.ParentBox)
            {
                if (ancestor.DerivedStyle.ActualDisplay is Keywords.TableHeaderGroup or Keywords.TableFooterGroup)
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// Where the <see cref="CssBoxFootnoteCall"/> replacing <paramref name="sourceBox"/> goes: at its own
        /// index for an inline source, and for a block-level one, inside an anonymous block box when the
        /// container holds other block-level content.
        /// </summary>
        /// <remarks>
        /// A container holds either block-level boxes or inline ones, never both
        /// (<see href="https://www.w3.org/TR/CSS21/visuren.html#anonymous-block-level">CSS 2.1 §9.2.1.1</see>),
        /// and the call is inline. So beside other block-level siblings it joins the anonymous block that
        /// <see cref="CorrectInlineBoxesParent"/> already made for the inline run next to it (merging the two
        /// runs the source was standing between into one), or gets one of its own. A container with no other
        /// block-level child simply holds the call, and a flex or grid container gives it an item of its own
        /// like any other child (an anonymous block there would be the item instead).
        /// </remarks>
        private static (CssBox Parent, int Index) LocateCall(CssBox container, CssBox sourceBox, int index)
        {
            if (sourceBox.IsInline || container.IsInline) return (container, index);

            if (container.DerivedStyle.ActualDisplay is Keywords.Flex or Keywords.InlineFlex or Keywords.Grid
                or Keywords.InlineGrid)
            {
                return (container, index);
            }

            static bool IsBlockLevelInFlow(CssBox b) => !b.IsInline && !b.IsFloated && !b.IsAbsolutelyPositioned
                                                        && !b.IsRunningPositioned;

            if (!container.Boxes.Any(b => !ReferenceEquals(b, sourceBox) && IsBlockLevelInFlow(b)))
            {
                return (container, index);
            }

            var previous = index > 0 ? container.Boxes[index - 1] : null;
            var next = index + 1 < container.Boxes.Count ? container.Boxes[index + 1] : null;

            if (previous is { IsInlineRunWrapper: true })
            {
                // The run after the source reads on from the call as one line flow.
                if (next is { IsInlineRunWrapper: true })
                {
                    foreach (var moved in next.Boxes.ToArray())
                    {
                        moved.ParentBox = previous;
                    }

                    container.Boxes.Remove(next);
                }

                return (previous, previous.Boxes.Count);
            }

            if (next is { IsInlineRunWrapper: true }) return (next, 0);

            var wrapper = CssBox.CreateBlock(container, null, sourceBox);
            wrapper.IsInlineRunWrapper = true;
            return (wrapper, 0);
        }

        private static void DetachOneFootnoteBody(CssBox container, CssBox sourceBox, HtmlContainerInt htmlContainer, CssValueParser valueParser, CssData cssData, MediaQueryContext media, ContainerQuerySizes? containerSizes)
        {
            var (callParent, callIndex) = LocateCall(container, sourceBox, container.Boxes.IndexOf(sourceBox));

            // CssBox's constructor auto-appends a non-null parent's Boxes list - remove-then-reinsert at
            // the chosen index, the same pattern CssData's ::before/::after/::marker synthesis and
            // EnsureListItemMarkers above both already use. The source itself is detached below, once the
            // call has taken its place.
            var callBox = new CssBoxFootnoteCall(callParent, sourceBox);
            callParent.Boxes.Remove(callBox);
            callParent.Boxes.Insert(callIndex, callBox);

            // Fully detach the body - it is never reachable via ordinary CssBox.Boxes walks again, the
            // same carve-out FragmentEmitter already documents for a repeating table <thead>/<tfoot>'s
            // CssProxyBox source subtree.
            // Assigned before the detach: CssBox.HtmlContainer walks the parent chain, and from here on
            // this body has no parent - so whether it (and the marker about to be built inside it) could
            // answer at all would otherwise depend on something having memoized it earlier. The footnote
            // counter bridge reads HtmlContainer from exactly these boxes.
            sourceBox.HtmlContainer = htmlContainer;
            sourceBox.ParentBox = null;

            // The source is very often inline-level (the dominant real case, a <sup>/<span> reference -
            // see the IsInline gate above), but per css-gcpm-3 a footnote's own body always renders as a
            // block-level note in the footnote area, regardless of its source's display. This isn't just
            // presentational: an inline box's real per-fragment position lives in its Rectangles map, only
            // ever populated by an *enclosing* inline formatting context's own line-building - which the
            // detached, single-child synthetic container FootnoteBodyLayout lays this out against never
            // establishes for it. Location/ActualBottom (what block layout - and everything downstream,
            // MarginBoxContentFragmentBuilder included - actually reads) would stay at their unset default
            // forever otherwise. Forcing Block here is safe: the source has already been fully detached
            // and never renders at its original inline position again.
            sourceBox.SetGeneratedDisplay(CssProperty<DisplayMode>.FromValue(Keywords.Block, DisplayMode.Block));

            var markerBox = new CssBoxFootnoteMarker(sourceBox, callBox);
            sourceBox.Boxes.Remove(markerBox);
            sourceBox.Boxes.Insert(0, markerBox);

            // No InheritStyle() call here: CascadeApplyStyles unconditionally re-defaults (its own step 1)
            // and re-inherits (step 2) as soon as it starts, so a pre-emptive inherit would just be
            // immediately discarded and redone - same as EnsureListItemMarkers's own synthesis above.
            CascadeApplyStyles(valueParser, callBox, cssData, media, containerSizes);
            CascadeApplyStyles(valueParser, markerBox, cssData, media, containerSizes);

            // These two boxes didn't exist yet when CorrectTextBoxes ran its own ApplyContent/ParseToWords
            // pass over the rest of the tree - do the same resolution for them here. ApplyNumber's own
            // guard leaves an author's explicit `content` override on ::footnote-call/::footnote-marker
            // alone; "1" is a placeholder pending the first real layout attempt's page assignment (see
            // HtmlContainerInt.ResolveFootnotesForThisAttempt), self-correcting on convergence like any
            // other provisional digit-width estimate in this codebase.
            CssContentEngine.ApplyContent(callBox);
            callBox.ApplyNumber(1);
            CssBidiParagraphResolver.ResolveOwnTextAsParagraph(callBox);
            if (!string.IsNullOrEmpty(callBox.Text)) callBox.ParseToWords();

            CssContentEngine.ApplyContent(markerBox);
            markerBox.ApplyNumber(1);
            CssBidiParagraphResolver.ResolveOwnTextAsParagraph(markerBox);
            if (!string.IsNullOrEmpty(markerBox.Text)) markerBox.ParseToWords();

            htmlContainer.FootnoteCalls.Add(callBox);
        }

        /// <summary>
        /// Depth-first, first-child-first search for the first descendant of <paramref name="box"/>
        /// carrying real, non-whitespace element text - the target for a <c>::first-letter</c> split.
        /// Stops at (does not descend into) any descendant that starts its own independent formatting
        /// context (block-level, table-parts, or an atomic inline-level box like inline-block) - CSS1's
        /// "first formatted line"/first-letter concept is scoped to <paramref name="box"/>'s own inline
        /// content, not a nested one. Also skips <c>::before</c>-generated content: first-letter targets
        /// the element's own real text only (a documented narrowing versus full CSS2.1, which does allow
        /// targeting generated content in some cases).
        /// </summary>
        private static CssBox? FindFirstLetterTargetTextBox(CssBox box)
        {
            foreach (var child in box.Boxes)
            {
                if (child.IsBeforePseudoElement || child.IsMarkerPseudoElement)
                    continue;

                if (child.Text != null)
                {
                    if (!string.IsNullOrWhiteSpace(child.Text))
                        return child;
                    continue;
                }

                if (IsFirstLetterScopeBoundary(child))
                    continue;

                var found = FindFirstLetterTargetTextBox(child);
                if (found != null) return found;
            }

            return null;
        }

        private static bool IsFirstLetterScopeBoundary(CssBox box) =>
            box is CssBoxMath || box.DerivedStyle.ActualDisplay is Keywords.Block or Keywords.Table or Keywords.TableRow
                or Keywords.TableRowGroup or Keywords.TableCell or Keywords.ListItem
                or Keywords.Flex or Keywords.InlineBlock or Keywords.InlineTable
                or Keywords.InlineFlex or Keywords.Grid or Keywords.InlineGrid;

        /// <summary>
        /// Splits <paramref name="textBox"/>'s text at the CSS1 §1.2 "first letter" boundary (skipping
        /// leading whitespace, then any leading run of Unicode punctuation categories Ps/Pe/Pi/Pf/Po
        /// immediately followed by one more character), inserting a new box holding that first-letter
        /// substring as <paramref name="textBox"/>'s preceding sibling and truncating
        /// <paramref name="textBox"/> to the remainder. The new box's <see cref="CssBox.ParentBox"/> is
        /// <paramref name="textBox"/>'s own real structural parent (so it inherits normally, e.g. bold
        /// from a nested <c>&lt;b&gt;</c>), while <see cref="CssBox.FirstLetterOriginatingBox"/> is set
        /// to <paramref name="originatingBox"/> (<c>E</c>, the element the <c>::first-letter</c>
        /// selector actually matched) purely for selector re-matching. Gives the new box a full,
        /// independent <see cref="CascadeApplyStyles"/> pass of its own - not just
        /// <see cref="StyleCarrier.InheritStyle(StyleCarrier?, bool)"/> - so author <c>E::first-letter</c>
        /// declarations actually apply on top of that inherited baseline, the same as
        /// <see cref="EnsureListItemMarkers"/> does for its own synthesized marker box.
        /// </summary>
        private static void SplitFirstLetter(CssValueParser valueParser, CssData cssData, MediaQueryContext media, CssBox originatingBox, CssBox textBox, ContainerQuerySizes? containerSizes = null)
        {
            var text = textBox.Text!;
            var idx = 0;

            while (idx < text.Length && char.IsWhiteSpace(text[idx]))
                idx++;

            if (idx >= text.Length) return;

            var letterStart = idx;

            while (idx < text.Length && IsFirstLetterPunctuation(text[idx]))
                idx++;

            if (idx < text.Length)
                idx++;

            var firstLetterText = text[letterStart..idx];
            var remainder = text[idx..];

            var parentBox = textBox.ParentBox!;
            var insertIndex = parentBox.Boxes.IndexOf(textBox);

            var firstLetterBox = new CssBox(parentBox, null)
            {
                IsFirstLetterPseudoElement = true,
                PseudoSource = originatingBox.HtmlTag?.Node?.AddPseudoElement(PseudoElementNames.FirstLetter),
                FirstLetterOriginatingBox = originatingBox,
                Text = firstLetterText
            };

            parentBox.Boxes.Remove(firstLetterBox);
            parentBox.Boxes.Insert(insertIndex, firstLetterBox);

            textBox.Text = remainder;
            if (textBox.TextOrigin is { } origin) origin.Offset += idx;

            // No InheritStyle() call here: CascadeApplyStyles below unconditionally re-defaults (its
            // own step 1) and re-inherits (step 2, box.InheritStyle()) as soon as it starts, so a
            // pre-emptive inherit here would just be immediately discarded and redone.
            CascadeApplyStyles(valueParser, firstLetterBox, cssData, media, containerSizes);

            ApplyInitialLetter(valueParser, originatingBox, firstLetterBox);
        }

        /// <summary>
        /// <c>initial-letter</c> (CSS Inline 3 §7.4) on a <c>::first-letter</c> box: floats the letter and sizes its font so its cap height
        /// spans from the cap line of the originating block's first line down to the baseline of line <c>sink</c> - for a size of N and a
        /// sink of N that is (N-1) line advances plus the block's own cap height - then places it with margins so the float's outer box
        /// ends at the bottom of line <c>sink</c>, which is what narrows those lines. The ordinary float placement does the rest.
        /// Horizontal writing modes only.
        /// </summary>
        private static void ApplyInitialLetter(CssValueParser valueParser, CssBox originatingBox, CssBox letterBox)
        {
            if (!InitialLetterGrammar.TryParse(letterBox.InitialLetter, out var size, out var sink) || size <= 0) return;

            var parentFont = originatingBox.ActualFont;
            var letterFont = letterBox.ActualFont;
            var lineHeight = originatingBox.ActualLineHeight;
            var parentSize = originatingBox.GetEmHeight();
            var letterSize = letterBox.GetEmHeight();
            if (lineHeight <= 0 || parentSize <= 0 || letterSize <= 0) return;

            var parentCap = FontMetricMeasurement.Ratio(parentFont, FontMetric.Cap) * parentSize;
            var letterCapRatio = FontMetricMeasurement.Ratio(letterFont, FontMetric.Cap);
            if (letterCapRatio <= 0) return;

            // Where the baseline of the originating block's first line sits, from the top of the line.
            var firstBaseline = ((lineHeight - parentFont.Height) / 2) + parentFont.Ascent;

            var letterFontSize = (((size - 1) * lineHeight) + parentCap) / letterCapRatio;
            var scale = letterFontSize / letterSize;
            var letterAscent = letterFont.Ascent * scale;
            var letterHeight = letterFont.Height * scale;

            var marginTop = ((sink - 1) * lineHeight) + firstBaseline - letterAscent;
            // The float's outer box ends a hair short of the bottom of line `sink` (so rounding in the point values cannot let it reach into the
            // next line). Its height is declared rather than left to the letter's line box because a negative margin-bottom is not honoured by the
            // float exclusion, which would keep narrowing a line too many; the glyph simply overflows the shorter box.
            var boxHeight = (sink * lineHeight) - marginTop - 0.05;

            static string Pt(double value) => value.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture) + "pt";

            CssUtils.SetPropertyValue(valueParser, letterBox, "float", "left");
            CssUtils.SetPropertyValue(valueParser, letterBox, "font-size", Pt(letterFontSize));
            letterBox.DerivedStyle.InvalidateFont();
            CssUtils.SetPropertyValue(valueParser, letterBox, "line-height", Pt(letterHeight));
            CssUtils.SetPropertyValue(valueParser, letterBox, "margin-top", Pt(marginTop));
            CssUtils.SetPropertyValue(valueParser, letterBox, "margin-bottom", "0");
            CssUtils.SetPropertyValue(valueParser, letterBox, "height", Pt(boxHeight));
        }

        /// <summary>
        /// CSS1 §1.2's first-letter punctuation categories: Ps/Pe/Pi/Pf/Po (open/close/initial-quote/
        /// final-quote/other punctuation) - deliberately excludes Pd (dash) and Pc (connector).
        /// </summary>
        private static bool IsFirstLetterPunctuation(char c)
        {
            var category = System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c);
            return category is System.Globalization.UnicodeCategory.OpenPunctuation
                or System.Globalization.UnicodeCategory.ClosePunctuation
                or System.Globalization.UnicodeCategory.InitialQuotePunctuation
                or System.Globalization.UnicodeCategory.FinalQuotePunctuation
                or System.Globalization.UnicodeCategory.OtherPunctuation;
        }

        /// <summary>
        /// Assigns the given css style rules to the given css box, applying only the declarations
        /// whose <c>!important</c> flag matches <paramref name="importantPass"/>.
        /// </summary>
        private static void AssignCssBlocks(
            CssValueParser valueParser,
            StyleCarrier box,
            IEnumerable<IStyleRule> rules,
            bool importantPass,
            IReadOnlyDictionary<string, string?>? revertTarget,
            IReadOnlyDictionary<string, string?>? revertLayerTarget,
            IReadOnlyDictionary<string, string>? customPropertyRevertTarget,
            IReadOnlyDictionary<string, string>? customPropertyRevertLayerTarget,
            PendingVarMap pendingVarProperties,
            IReadOnlySet<string>? skipPropertyNames = null)
        {
            foreach (var rule in rules)
                AssignCssBlock(valueParser, box, rule, importantPass, revertTarget, revertLayerTarget, customPropertyRevertTarget, customPropertyRevertLayerTarget, pendingVarProperties, skipPropertyNames);
        }

        /// <summary>
        /// Applies the author cascade for one importance pass, banding rules by <c>@layer</c> rank so
        /// <c>revert-layer</c> can roll a property back to the value it had before the current layer
        /// began — i.e. the winning value from all lower-priority layers of the author origin plus the
        /// prior origins (CSS Cascade 5 §6.1). Because the normal pass applies ascending rank and the
        /// <c>!important</c> pass applies descending rank, "the box state captured just before this
        /// rule's rank band" is the correct <c>revert-layer</c> target in both. <paramref name="revertTarget"/>
        /// (the prior-origin snapshot, for plain <c>revert</c>) is unchanged across the whole pass. The
        /// per-band snapshots are only taken when <paramref name="captureLayerBands"/> is set (layers
        /// exist and some rule uses <c>revert-layer</c>); otherwise this is a plain in-order apply.
        /// </summary>
        private static void ApplyAuthorRulesInLayerBands(
            CssValueParser valueParser,
            StyleCarrier box,
            IReadOnlyList<CssData.LayeredStyleRule> rules,
            bool importantPass,
            IReadOnlyDictionary<string, string?>? revertTarget,
            IReadOnlyDictionary<string, string>? customPropertyRevertTarget,
            bool captureLayerBands,
            PendingVarMap pendingVarProperties,
            IReadOnlySet<string>? skipPropertyNames = null)
        {
            var revertLayerTarget = revertTarget;
            var customPropertyRevertLayerTarget = customPropertyRevertTarget;
            int? currentBandRank = null;

            foreach (var layered in rules)
            {
                if (captureLayerBands && layered.LayerRank != currentBandRank)
                {
                    currentBandRank = layered.LayerRank;
                    revertLayerTarget = CssUtils.SnapshotProperties(box);
                    customPropertyRevertLayerTarget = CssUtils.SnapshotCustomProperties(box);
                }

                AssignCssBlock(valueParser, box, layered.Rule, importantPass, revertTarget, revertLayerTarget, customPropertyRevertTarget, customPropertyRevertLayerTarget, pendingVarProperties, skipPropertyNames);
            }
        }

        /// <summary>
        /// Puts the author's and the inline style's <c>!important</c> declarations that the animation step reads on the box ahead
        /// of it: the <c>animation-*</c> properties, the custom properties and <c>color</c>. The step sits before the important
        /// phases (the animation origin outranks normal declarations only), but
        /// <list type="bullet">
        /// <item>the animation-* properties decide <em>which</em> animations exist, so <c>animation: none !important</c> must
        /// already have taken effect when they are read, and <c>animation: fade 1s !important</c> must already be there;</item>
        /// <item>a <c>var()</c> in an animated property (or in a keyframe) resolves against the custom properties as they stand, so
        /// an <c>!important</c> custom property has to be there for it to be seen;</item>
        /// <item><c>currentcolor</c> in a keyframe stands for the box's <c>color</c>, which an <c>!important</c> declaration
        /// outranks the animation to set.</item>
        /// </list>
        /// Phase 6 applies the same declarations again, to the same result. <c>revert</c> and <c>revert-layer</c> are left to that
        /// phase. Returns whether an <c>!important</c> <c>color</c> was put on the box, which the animation then leaves alone.
        /// </summary>
        private static bool PreApplyImportantForAnimation(
            CssValueParser valueParser,
            StyleCarrier box,
            IReadOnlyList<CssData.LayeredStyleRule> authorImportant,
            IStyleRule? inlineRule,
            PendingVarMap pendingVarProperties,
            HashSet<string> importantCustomProperties)
        {
            var colorIsImportant = false;

            foreach (var layered in authorImportant)
                colorIsImportant |= PreApplyImportantDeclarations(valueParser, box, layered.Rule, pendingVarProperties, importantCustomProperties);

            if (inlineRule is not null)
                colorIsImportant |= PreApplyImportantDeclarations(valueParser, box, inlineRule, pendingVarProperties, importantCustomProperties);

            return colorIsImportant;
        }

        private static bool PreApplyImportantDeclarations(CssValueParser valueParser, StyleCarrier box, IStyleRule rule, PendingVarMap pendingVarProperties, HashSet<string> importantCustomProperties)
        {
            var colorIsImportant = false;

            foreach (var prop in rule.Style)
            {
                if (!prop.IsImportant) continue;

                if (PropertyFactory.IsCustomPropertyName(prop.Name))
                {
                    // A custom property is only stored here; var() against it resolves at the end (or when the animation settles a
                    // property it owns), so the store alone is what the step needs. It outranks the animation origin, which therefore leaves it be.
                    importantCustomProperties.Add(prop.Name);
                    if (prop.Value is not (Keywords.Revert or Keywords.RevertLayer))
                        AssignCustomPropertyDeclaration(box, prop, null, null);
                    continue;
                }

                var isColor = prop.Name.Equals("color", StringComparison.OrdinalIgnoreCase);
                if (!isColor && !prop.Name.StartsWith("animation", StringComparison.OrdinalIgnoreCase)) continue;

                // As the cascade proper reads the global keywords: unset is inherit for an inherited property (color) and initial
                // for the rest (the animation properties).
                var value = prop.Value switch
                {
                    Keywords.Inherit when box.ParentCarrier != null => CssUtils.GetPropertyValue(box.ParentCarrier!, prop.Name),
                    Keywords.Unset when CssDefaults.InheritedProperties.Contains(prop.Name) && box.ParentCarrier != null => CssUtils.GetPropertyValue(box.ParentCarrier!, prop.Name),
                    Keywords.Inherit or Keywords.Initial or Keywords.Unset => CssDefaults.GetInitialValue(prop.Name),
                    Keywords.Revert or Keywords.RevertLayer => null,
                    _ => prop.Value
                };

                if (value is null) continue;

                if (SubstitutionFunctions.InText(value))
                {
                    pendingVarProperties[prop.Name] = value;
                }
                else
                {
                    // A plain value supersedes an earlier deferred var() one for the same property, as in the cascade proper; left in
                    // place, the animation would settle it over this value.
                    pendingVarProperties.NotePlain(prop.Name);
                    CssUtils.SetPropertyValue(valueParser, box, prop.Name, value);
                }

                colorIsImportant |= isColor;
            }

            return colorIsImportant;
        }

        /// <summary>
        /// Checks whether any declaration in the given rules literally uses the revert/revert-layer keyword,
        /// so the (relatively expensive) property snapshot used as their revert target only needs to be
        /// captured when it can actually be consulted.
        /// </summary>
        private static bool RulesUseRevertKeyword(IEnumerable<IStyleRule> rules)
        {
            foreach (var rule in rules)
            {
                foreach (var prop in rule.Style)
                {
                    if (prop.Value is Keywords.Revert or Keywords.RevertLayer)
                        return true;
                }
            }

            return false;
        }

        private static bool RulesUseRevertKeyword(List<CssData.LayeredStyleRule> rules)
        {
            // Indexed, not rules.Select(r => r.Rule): this runs for every box, and the iterator it allocated is per call.
            for (var i = 0; i < rules.Count; i++)
            {
                foreach (var prop in rules[i].Rule.Style)
                {
                    if (prop.Value is Keywords.Revert or Keywords.RevertLayer)
                        return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Checks whether any declaration literally uses <c>revert-layer</c> specifically (not plain
        /// <c>revert</c>), so the per-layer band snapshots are only taken when they can be consulted.
        /// </summary>
        private static bool RulesUseRevertLayerKeyword(IEnumerable<CssData.LayeredStyleRule> rules)
        {
            foreach (var layered in rules)
            {
                foreach (var prop in layered.Rule.Style)
                {
                    if (prop.Value is Keywords.RevertLayer)
                        return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Assigns the given css style block properties to the given css box, applying only the
        /// declarations whose <c>!important</c> flag matches <paramref name="importantPass"/> (the
        /// caller is expected to call this once per origin per pass - see <see cref="CascadeApplyStyles"/>
        /// - so that within a properly-ordered sequence of calls, "last write wins" alone produces the
        /// spec-correct result without needing to track which property names were already locked by an
        /// earlier !important declaration).
        /// Handles all five CSS global keywords: inherit, initial, unset, revert, revert-layer.
        /// Custom property declarations (--foo) are routed to <see cref="AssignCustomPropertyDeclaration"/> instead,
        /// since those keywords mean something different for an open-ended, case-sensitive property store.
        /// Regular declarations whose value contains var(...) are deferred into <paramref name="pendingVarProperties"/>
        /// rather than applied immediately — see <see cref="ResolveDeferredVarProperties"/> for why.
        /// </summary>
        /// <param name="valueParser">the css value parser to use</param>
        /// <param name="box">the css box to assign css to</param>
        /// <param name="stylesheetRule">the stylesheet rule to assign</param>
        /// <param name="importantPass">true to apply only <c>!important</c> declarations, false to apply only normal ones</param>
        /// <param name="revertTarget">Property snapshot representing the prior cascade origin, used for <c>revert</c></param>
        /// <param name="revertLayerTarget">Property snapshot representing the state before the current cascade layer (lower-priority layers + prior origins), used for <c>revert-layer</c>; equals <paramref name="revertTarget"/> outside layered author content</param>
        /// <param name="customPropertyRevertTarget">Case-sensitive custom-property snapshot for <c>revert</c></param>
        /// <param name="customPropertyRevertLayerTarget">Case-sensitive custom-property snapshot for <c>revert-layer</c></param>
        /// <param name="pendingVarProperties">Accumulates regular declarations whose value contains var(...), keyed by property name</param>
        /// <param name="skipPropertyNames">
        /// Property names to leave untouched during a non-<c>!important</c> pass - used only by the
        /// declarative document-building API's <see cref="ApplyDeclarativeStylesheet"/> to protect a value
        /// <see cref="Utils.CssPropertyFactory.Set(CssBox, string, string)"/> already assigned directly, the
        /// same precedence an inline <c>style=""</c> attribute would have over an author stylesheet. An <c>!important</c>
        /// declaration always applies regardless (matches real CSS: <c>!important</c> beats inline). Null
        /// for every ordinary HTML cascade call.
        /// </param>
        private static void AssignCssBlock(
            CssValueParser valueParser,
            StyleCarrier box,
            IStyleRule stylesheetRule,
            bool importantPass,
            IReadOnlyDictionary<string, string?>? revertTarget,
            IReadOnlyDictionary<string, string?>? revertLayerTarget,
            IReadOnlyDictionary<string, string>? customPropertyRevertTarget,
            IReadOnlyDictionary<string, string>? customPropertyRevertLayerTarget,
            PendingVarMap pendingVarProperties,
            IReadOnlySet<string>? skipPropertyNames = null)
        {
            // color-scheme decides which arm of a light-dark() the other declarations of this rule take (a gradient's colour stops are read as the
            // declaration is applied), whichever order the rule writes them in, so a plain value of it is applied first. It is applied again in its
            // place below, which changes nothing.
            foreach (var early in stylesheetRule.Style)
            {
                if (early.IsImportant == importantPass && early.Name.Equals(PropertyNames.ColorScheme, StringComparison.OrdinalIgnoreCase)
                    && !CssGlobalKeywords.TryParse(early.Value, out _) && !SubstitutionFunctions.InText(early.Value))
                    CssUtils.SetPropertyValue(valueParser, box, early.Name, early.Value);
            }

            foreach (var prop in stylesheetRule.Style)
            {
                if (prop.IsImportant != importantPass)
                    continue;

                if (!importantPass && skipPropertyNames is { Count: > 0 } && skipPropertyNames.Contains(prop.Name))
                    continue;

                if (PropertyFactory.IsCustomPropertyName(prop.Name))
                {
                    AssignCustomPropertyDeclaration(box, prop, customPropertyRevertTarget, customPropertyRevertLayerTarget);
                    continue;
                }

                // background-image holds parsed layers, not text, so it has no string getter for the generic inherit below to read: copy the parent's layers.
                if (prop.Value == Keywords.Inherit && box.ParentCarrier != null && prop.Name.Equals("background-image", StringComparison.OrdinalIgnoreCase))
                {
                    pendingVarProperties.NotePlain(prop.Name);
                    box.BackgroundImages = box.ParentCarrier.BackgroundImages?.Select(image => image?.CopyForInheritance()).ToList();
                    continue;
                }

                var value = prop.Value switch
                {
                    Keywords.Inherit when box.ParentCarrier != null
                        => CssUtils.GetPropertyValue(box.ParentCarrier!, prop.Name),
                    Keywords.Inherit
                        => CssDefaults.GetInitialValue(prop.Name),
                    Keywords.Initial
                        => CssDefaults.GetInitialValue(prop.Name),
                    Keywords.Unset when CssDefaults.InheritedProperties.Contains(prop.Name) && box.ParentCarrier != null
                        => CssUtils.GetPropertyValue(box.ParentCarrier!, prop.Name),
                    Keywords.Unset
                        => CssDefaults.GetInitialValue(prop.Name),
                    Keywords.Revert
                        => revertTarget is not null && revertTarget.TryGetValue(prop.Name, out var rv)
                            ? rv
                            : CssDefaults.GetInitialValue(prop.Name),
                    Keywords.RevertLayer
                        => revertLayerTarget is not null && revertLayerTarget.TryGetValue(prop.Name, out var rvl)
                            ? rvl
                            : CssDefaults.GetInitialValue(prop.Name),
                    _ => VendorValueAliases.Normalize(prop.Name, prop.Value)
                };

                if (value is null) continue;

                // The 2009 flexbox container properties translate onto the standard flex properties (see LegacyBox).
                if (LegacyBox.TryApply(valueParser, box, prop.Name, value)) continue;

                if (SubstitutionFunctions.InText(value))
                {
                    // Overwrites any earlier pending entry for this name (last write wins).
                    pendingVarProperties[prop.Name] = value;
                    box.StampDeferredLogicalOrder(prop.Name);
                    continue;
                }

                // A later plain value supersedes an earlier deferred var() value for the same property.
                pendingVarProperties.NotePlain(prop.Name);

                // Typed fast-path: a non-global-keyword value carries its Layer A parse as a CssProperty<T>
                // (e.g. grid-template-* -> GridTemplate); apply it straight to the box without re-parsing. A
                // global keyword's `value` is the RESOLVED string (parent/initial/revert target) and its
                // DeclaredValue is not a typed carrier, so it falls through to the string setter.
                // Cheapest test first. _typedPropertySetters has two entries, so on any document
                // that is not a grid this path cannot fire — but the old operand order ran
                // CssGlobalKeywords.TryParse (five OrdinalIgnoreCase comparisons) on every
                // declaration of every box first, to answer a question the two-entry lookup
                // settles outright. All three tests are pure; the side-effecting setter is still last.
                if (CssUtils.HasTypedPropertySetter(prop.Name)
                    && !CssGlobalKeywords.TryParse(prop.Value, out _)
                    && prop is Property typedProp
                    && CssUtils.TrySetTypedPropertyValue(box, prop.Name, typedProp.DeclaredValue))
                {
                    continue;
                }

                CssUtils.SetPropertyValue(valueParser, box, prop.Name, value);
            }
        }

        /// <summary>
        /// Assigns a single custom property (--foo) declaration to the box's custom-property store.
        /// Unlike regular properties, custom properties are always inherited, their names are case-sensitive,
        /// and their global keywords resolve against the custom-property dictionary rather than the fixed,
        /// known-property switch used by <see cref="AssignCssBlock"/>. The stored value is left unresolved
        /// (it may itself contain var(...)) — resolution happens once, later, in <see cref="ResolveDeferredVarProperties"/>,
        /// which is what makes multi-hop var() graph resolution correct regardless of declaration order.
        /// </summary>
        private static void AssignCustomPropertyDeclaration(
            StyleCarrier box,
            IProperty prop,
            IReadOnlyDictionary<string, string>? customPropertyRevertTarget,
            IReadOnlyDictionary<string, string>? customPropertyRevertLayerTarget)
        {
            var rawValue = prop.Value switch
            {
                Keywords.Inherit // explicit inherit always takes the parent's value
                    => box.ParentCarrier?.CustomProperties != null &&
                       box.ParentCarrier.CustomProperties.TryGetValue(prop.Name, out var pv)
                        ? pv
                        : null,
                // unset = inherit if the property inherits (the default, and every unregistered custom
                // property), else initial (=> absent here, then resolved to its initial-value via @property).
                Keywords.Unset
                    => CustomPropertyInherits(box, prop.Name) &&
                       box.ParentCarrier?.CustomProperties != null &&
                       box.ParentCarrier.CustomProperties.TryGetValue(prop.Name, out var uv)
                        ? uv
                        : null,
                Keywords.Initial
                    => null, // guaranteed-invalid value => property becomes absent
                Keywords.Revert
                    => customPropertyRevertTarget != null &&
                       customPropertyRevertTarget.TryGetValue(prop.Name, out var rv)
                        ? rv
                        : null,
                Keywords.RevertLayer
                    => customPropertyRevertLayerTarget != null &&
                       customPropertyRevertLayerTarget.TryGetValue(prop.Name, out var rvl)
                        ? rvl
                        : null,
                _ => prop.Value
            };

            if (rawValue is not null)
                box.CustomPropertiesForWrite()[prop.Name] = rawValue;
            else if (box.CustomProperties is { } held && held.ContainsKey(prop.Name))
                box.CustomPropertiesForWrite().Remove(prop.Name);
            else
                box.CustomProperties ??= [];
        }

        /// <summary>
        /// Whether a custom property inherits: true for every unregistered custom property (the CSS default)
        /// and for one registered via <c>@property</c> with <c>inherits: true</c>; false only when registered
        /// with <c>inherits: false</c>.
        /// </summary>
        private static bool CustomPropertyInherits(StyleCarrier box, string name)
        {
            return box.HtmlContainer?.RegisteredProperties is not { } registered
                   || !registered.TryGetValue(name, out var reg)
                   || reg.Inherits;
        }

        /// <summary>
        /// Resolves every regular property deferred during the cascade's three phases (see
        /// <see cref="AssignCssBlock"/>) now that this box's custom properties reflect their FINAL cascaded
        /// (though not yet var()-resolved) values. Resolution is graph-based and memoized per box via a shared
        /// `resolvedCache`/`resolving`/`cyclic` triple, so multi-hop cyclic references (e.g. --a: var(--b);
        /// --b: var(--c); --c: var(--a);) are detected correctly regardless of which pending property triggers
        /// the lookup first.
        /// </summary>
        /// <param name="valueParser">The cascade's value parser.</param>
        /// <param name="box">The box being cascaded.</param>
        /// <param name="pendingVarProperties">The deferred declarations, keyed by property name.</param>
        /// <param name="only">When given, resolves just the entries whose property name it accepts and removes them
        /// from <paramref name="pendingVarProperties"/>; the animation step uses this to settle the properties it is
        /// about to animate, so their underlying value is real and nothing resolves over the animated value later.</param>
        internal static void ResolveDeferredVarProperties(CssValueParser valueParser, StyleCarrier box, PendingVarMap pendingVarProperties, Func<string, bool>? only = null)
        {
            if (pendingVarProperties.Count == 0) return;

            var resolvedCache = new Dictionary<string, string>();
            var resolving = new HashSet<string>();
            var cyclic = new HashSet<string>();

            var registered = box.HtmlContainer?.RegisteredProperties;
            // Also made when nothing is registered: attr() reads an attribute as a type, which takes the value parser.
            var context = new CssVarResolver.VarContext(registered ?? (IReadOnlyDictionary<string, RegisteredProperty>)new Dictionary<string, RegisteredProperty>(), valueParser);

            // In the order the declarations were written, so a later one wins as it does in the cascade.
            var entries = (only is null ? pendingVarProperties.ToList() : [.. pendingVarProperties.Where(entry => only(entry.Key))])
                .OrderBy(entry => pendingVarProperties.OrderOf(entry.Key))
                .ToList();

            box.KeepLogicalDeclarationOrder(true);
            try
            {
            foreach (var (name, rawValue) in entries)
            {
                var position = pendingVarProperties.OrderOf(name);
                if (CssVarResolver.UsesSiblingPosition(rawValue)) box.UsesSiblingPosition = true;
                var result = CssVarResolver.Substitute(box.SelectorNode, rawValue, resolvedCache, resolving, cyclic, context);
                var finalValue = result.Success ? result.Value : GetGuaranteedInvalidFallback(box, name);

                if (finalValue is not null)
                    ApplyResolvedPropertyValue(valueParser, box, name, finalValue, pendingVarProperties, position);

                if (only is not null)
                    pendingVarProperties.Remove(name);
            }
            }
            finally
            {
                box.KeepLogicalDeclarationOrder(false);
            }
        }

        /// <summary>
        /// Applies a fully var()-resolved property value to the box. Shorthand properties (e.g. "background")
        /// are re-parsed through the real CSS-OM shorthand converter and expanded into longhands here, because
        /// unlike margin/padding/border/font/flex/list-style, not every shorthand has a "whole string" case in
        /// <see cref="CssUtils.SetPropertyValue"/> — that switch normally only ever receives longhands, since
        /// shorthands are expanded into them at parse time (<c>StyleDeclaration.SetShorthand</c>), a step
        /// var()-containing shorthands deliberately skip (see <c>StylesheetComposer.FillDeclarations</c>)
        /// because they can't be split into per-longhand slices until their var() references are resolved,
        /// which has only just happened here.
        /// </summary>
        private static void ApplyResolvedPropertyValue(CssValueParser valueParser, StyleCarrier box, string name, string value, PendingVarMap pending, int position)
        {
            // Re-parse through the real Layer A converter for every var()-resolved declaration, not just
            // shorthands, so calc()-family (and any other) expressions are validated and canonicalized the
            // same way a literal declaration would be, instead of being handed to Layer B unchecked.
            var reparsed = StylesheetParser.Default.ParseDeclaration($"{name}: {value}");

            if (reparsed is ShorthandProperty { HasValue: true } shorthand)
            {
                var longhands = PropertyFactory.Instance.CreateLonghandsFor(name);
                shorthand.Export(longhands);

                foreach (var longhand in longhands)
                {
                    // A longhand written after the shorthand wins over what the shorthand sets (or resets) it to.
                    if (pending.IsSetPlainAfter(longhand.Name, position))
                        continue;

                    // A sub-property the shorthand text didn't mention must still reset to its CSS-spec
                    // initial value (e.g. a prior "font-style: italic" must not survive a later
                    // "font: bold var(--sz) Arial") - matching what the non-var() shorthand path
                    // (StyleDeclaration.SetShorthand/ShorthandProperty.Export) does. Export now gives an
                    // omitted longhand HasValue:true with the literal "initial" sentinel (rather than
                    // HasValue:false) so it can win the normal cascade against an earlier rule's real
                    // value - AssignCssBlock's switch resolves that sentinel for the non-var() path, but
                    // this var()-resolution path calls SetPropertyValue directly, bypassing that switch,
                    // so it must resolve the sentinel itself here (same as an explicit HasValue:false).
                    var longhandValue = longhand.HasValue && longhand.Value != Keywords.Initial
                        ? longhand.Value
                        : CssDefaults.GetInitialValue(longhand.Name);
                    if (longhandValue is not null)
                        CssUtils.SetPropertyValue(valueParser, box, longhand.Name, longhandValue);
                }

                return;
            }

            if (reparsed is { HasValue: true } property)
            {
                // Reuse the reparsed declaration's typed Layer A value (the single parse of the resolved
                // string) when the property carries one; otherwise apply its string value.
                if (!CssUtils.TrySetTypedPropertyValue(box, name, property.DeclaredValue))
                    CssUtils.SetPropertyValue(valueParser, box, name, property.Value);
            }
        }


        /// <summary>
        /// The value a property falls back to when a var() reference in it is guaranteed-invalid — reuses
        /// the exact same expression as the `unset` keyword arm in <see cref="AssignCssBlock"/>, for consistency.
        /// </summary>
        private static string? GetGuaranteedInvalidFallback(StyleCarrier box, string propName)
        {
            return CssDefaults.InheritedProperties.Contains(propName) && box.ParentCarrier is { } parentCarrier
                ? CssUtils.GetPropertyValue(parentCarrier, propName)
                : CssDefaults.GetInitialValue(propName);
        }

        /// <summary>
        /// Clone css data if it has not already been cloned.<br/>
        /// Used to preserve the base css data used when changed by style inside html.
        /// </summary>
        private static void CloneCssData(ref CssData cssData, ref bool cssDataChanged)
        {
            if (cssDataChanged) return;

            cssDataChanged = true;
            cssData = cssData.Clone();
        }

        /// <summary>
        /// Translates deprecated HTML presentational attributes (e.g. <c>align</c>, <c>bgcolor</c>,
        /// <c>border</c>) directly into their equivalent typed <see cref="CssBox"/> properties, bypassing
        /// the CSS cascade, per legacy HTML rendering conventions.
        /// </summary>
        /// <param name="tag">The source element whose attributes are translated.</param>
        /// <param name="box">The box receiving the translated presentational values.</param>
        /// <param name="valueParser">Used to resolve <c>face</c> against installed font families via <see cref="CssValueParser.GetFontFamilyByName"/>.</param>
        private static void TranslateAttributes(HtmlTag tag, StyleCarrier box, CssValueParser valueParser)
        {
            CenterTableInLegacyCenteredParent(tag, box);
            StopTableInheritingLegacyTextAlign(tag, box);
            TranslateTableRulesAttribute(tag, box);

            if (!tag.HasAttributes()) return;

            // HTML's presentational attributes (color, face, size, bgcolor, width...) are not MathML's: Core 2.1.5 maps only its own, and the deprecated
            // MathML 3 ones (color, fontfamily, background...) to nothing.
            if (box.InForeignContent && IsInsideMath(box))
            {
                TranslateMathAttributes(tag, box, valueParser);
                return;
            }

            foreach (var attKey in tag.Attributes!.Keys)
            {
                var value = tag.Attributes[attKey];
                var att = attKey.ToLowerInvariant();

                switch (att)
                {
                    case HtmlConstants.Align:
                        TranslateAlign(tag, box, value);
                        break;
                    case HtmlConstants.Clear when tag.Name.Equals("br", StringComparison.OrdinalIgnoreCase):
                        TranslateBrClear(box, valueParser, value);
                        break;
                    case HtmlConstants.Background:
                        box.BackgroundImages = [new CssImage.Url(value.ToLower())];
                        break;
                    case HtmlConstants.Bgcolor:
                        box.BackgroundColor = value.ToLower();
                        break;
                    case HtmlConstants.Border:
                        TranslateBorder(tag, box, value);
                        break;
                    case HtmlConstants.Bordercolor:
                        box.BorderLeftColor = box.BorderTopColor = box.BorderRightColor = box.BorderBottomColor = value.ToLower();
                        break;
                    case HtmlConstants.Cellspacing:
                        box.BorderSpacing = TranslateLength(value);
                        break;
                    // A table's cellpadding and border reach its cells through TranslateTableCellAttributes,
                    // from each cell's own cascade.
                    case HtmlConstants.Color:
                        box.Color = value.ToLower();
                        break;
                    case HtmlConstants.Face:
                        TranslateFace(box, valueParser, value);
                        break;
                    case HtmlConstants.Height:
                        if (IsCanvas(tag))
                        {
                            // A canvas's attribute is the size of its bitmap, a whole number of pixels read by the rules for non-negative integers; there is no length or
                            // percentage in it, and one that cannot be read leaves the box its default intrinsic size.
                            if (Utils.HtmlIntegerParser.TryParseNonNegative(value, out var canvasHeight) && canvasHeight <= int.MaxValue)
                                box.Height = string.Format(NumberFormatInfo.InvariantInfo, "{0}px", canvasHeight);
                            break;
                        }

                        box.Height = TranslateLength(value);
                        break;
                    case HtmlConstants.Hspace:
                        box.MarginRight = box.MarginLeft = CssKeywordOrValueParser.FromCssText<AutoKeyword, LengthOrCalc>(
                            TranslateLength(value), Map.AutoKeywords, CssValueParser.TryParseLengthOrCalc, AutoKeyword.Auto);
                        break;
                    case HtmlConstants.Nowrap:
                        // HTML Standard 15.3.8: in quirks mode a td or th with a nowrap attribute and a width attribute that is a length (not a
                        // percentage) wraps as usual: its width, not its content, decides how wide it is.
                        box.TextWrapMode = IsQuirksCellWithLengthWidth(tag, box)
                            ? CssProperty<TextWrapMode>.FromValue(Keywords.Wrap, TextWrapMode.Wrap)
                            : CssProperty<TextWrapMode>.FromValue(Keywords.Nowrap, TextWrapMode.NoWrap);
                        break;
                    case HtmlConstants.Size:
                        TranslateSize(tag, box, value);
                        break;
                    case HtmlConstants.Type:
                        TranslateListType(tag, box, value);
                        break;
                    case HtmlConstants.Valign:
                        // An unrecognized value must leave the box's already-cascaded vertical-align alone
                        // (issue #642) rather than forcing baseline - CssKeywordOrValueParser.FromCssText
                        // always assigns something (its own fallback branch), so it can't express "don't
                        // touch it"; the membership check has to happen here instead. valign's own grammar
                        // (HTML4 §11.3.2) is keyword-only, so a length/percentage never legitimately
                        // reaches here either - TryParseLengthOrCalc is only consulted after the keyword
                        // map misses, same as every other keyword-or-value attribute translation.
                        if (Map.VerticalAlignments.ContainsKey(value.Trim()))
                            box.VerticalAlign = CssKeywordOrValueParser.FromCssText<VerticalAlignment, LengthOrCalc>(
                                value, Map.VerticalAlignments, CssValueParser.TryParseLengthOrCalc, VerticalAlignment.Baseline);
                        break;
                    case HtmlConstants.Vspace:
                        box.MarginTop = box.MarginBottom = CssKeywordOrValueParser.FromCssText<AutoKeyword, LengthOrCalc>(
                            TranslateLength(value), Map.AutoKeywords, CssValueParser.TryParseLengthOrCalc, AutoKeyword.Auto);
                        break;
                    case HtmlConstants.Width:
                        if (IsCanvas(tag))
                        {
                            if (Utils.HtmlIntegerParser.TryParseNonNegative(value, out var canvasWidth) && canvasWidth <= int.MaxValue)
                                box.Width = string.Format(NumberFormatInfo.InvariantInfo, "{0}px", canvasWidth);
                            break;
                        }

                        box.Width = TranslateLength(value);
                        break;
                }
            }
        }

        /// <summary>
        /// Whether <paramref name="box"/> is foreign content of a formula. Inline SVG is foreign content too, and its elements take part in the sharing: what a rule can tell of
        /// an element is the same for them (the rules that matched are part of what a shared style is found by, and the signature compares names exactly), and what
        /// is read of an SVG box's style afterwards is read from the style itself. A formula's elements are laid out from attributes (and text) the style does not hold.
        /// </summary>
        private static bool IsInsideFormula(CssBox box) => box.IsWithinForeignContent && IsInsideMath(box);

        private static bool IsInsideMath(StyleCarrier box)
        {
            for (var ancestor = box; ancestor is not null; ancestor = ancestor.ParentCarrier)
            {
                if (ancestor.IsFormulaBox) return true;
            }

            return false;
        }

        /// <summary>
        /// MathML Core 2.1.5, "Legacy MathML style attributes": <c>mathcolor</c> and <c>mathbackground</c> (a CSS colour) are presentational hints for
        /// <c>color</c> and <c>background-color</c>, and <c>mathsize</c> (a length or percentage) for <c>font-size</c>. A value that is not valid maps to
        /// nothing. (Core 2.1.4: <c>dir</c> reaches <c>direction</c> through the user-agent sheet.)
        /// </summary>
        private static void TranslateMathAttributes(HtmlTag tag, StyleCarrier box, CssValueParser valueParser)
        {
            foreach (var (name, raw) in tag.Attributes!)
            {
                var value = raw.Trim();
                switch (name)
                {
                    case "mathcolor" when valueParser.IsColorValid(value):
                        box.Color = value.ToLowerInvariant();
                        break;
                    case "mathbackground" when valueParser.IsColorValid(value):
                        box.BackgroundColor = value.ToLowerInvariant();
                        break;
                    // Core 3.2.2: mathvariant="normal" on an mi is the one value with a mapping, text-transform: none (an mi otherwise takes math-auto).
                    case "mathvariant" when tag.Name == "mi" && value.Equals("normal", StringComparison.OrdinalIgnoreCase):
                        box.TextTransform = CssProperty<TextTransform>.FromValue(Keywords.None, TextTransform.None);
                        break;
                    case "mathsize" when !Map.FontSizeKeywords.ContainsKey(value) && CssValueParser.TryParseLengthOrCalc(value, out _):
                        // Through the property's own setter, which resolves a percentage or em against the parent's size as a declaration would.
                        CssUtils.SetPropertyValue(valueParser, box, "font-size", value);
                        break;
                }
            }
        }

        /// <summary>
        /// Maps the <c>type</c> attribute of <c>ol</c>, <c>ul</c> and <c>li</c> to <c>list-style-type</c>
        /// (HTML Standard rendering, Lists): <c>1</c>/<c>a</c>/<c>A</c>/<c>i</c>/<c>I</c> on <c>ol</c> and <c>li</c>
        /// (case-sensitive), <c>disc</c>/<c>circle</c>/<c>square</c> on <c>ul</c> and <c>li</c> (ASCII case-insensitive).
        /// An unrecognized value leaves the box alone.
        /// </summary>
        private static void TranslateListType(HtmlTag tag, StyleCarrier box, string value)
        {
            var isOl = tag.Name.Equals("ol", StringComparison.OrdinalIgnoreCase);
            var isUl = tag.Name.Equals("ul", StringComparison.OrdinalIgnoreCase);
            var isLi = tag.Name.Equals(HtmlConstants.Li, StringComparison.OrdinalIgnoreCase);
            if (!isOl && !isUl && !isLi) return;

            if (isOl || isLi)
            {
                var numbering = value switch
                {
                    "1" => "decimal",
                    "a" => "lower-alpha",
                    "A" => "upper-alpha",
                    "i" => "lower-roman",
                    "I" => "upper-roman",
                    _ => null
                };
                if (numbering is not null)
                {
                    box.ListStyleType = numbering;
                    return;
                }
            }

            if (isUl || isLi)
            {
                foreach (var bullet in new[] { "disc", "circle", "square" })
                {
                    if (value.Equals(bullet, StringComparison.OrdinalIgnoreCase))
                    {
                        box.ListStyleType = bullet;
                        return;
                    }
                }
            }
        }

        /// <summary>
        /// A table does not inherit the alignment of a <c>&lt;center&gt;</c> or of an <c>align</c> attribute around it: a browser maps those to
        /// <c>-webkit-center</c> and the like, and resets such a value to <c>start</c> on a table (Blink and WebKit <c>StyleAdjuster</c>), so the text in the
        /// table's cells stays at the start edge. A <c>text-align</c> from a style rule is still inherited: the nearest ancestor that gives the value is
        /// looked for, and only one that is such an element resets it.
        /// </summary>
        private static void StopTableInheritingLegacyTextAlign(HtmlTag tag, StyleCarrier box)
        {
            if (!tag.Name.Equals(HtmlConstants.Table, StringComparison.OrdinalIgnoreCase)) return;

            for (var ancestor = box.ParentCarrier; ancestor is not null; ancestor = ancestor.ParentCarrier)
            {
                if (ancestor.ElementTag is { } source
                    && (source.Name.Equals("center", StringComparison.OrdinalIgnoreCase)
                        || (!source.Name.Equals(HtmlConstants.Table, StringComparison.OrdinalIgnoreCase)
                            && source.HasAttributes() && source.Attributes!.ContainsKey(HtmlConstants.Align))))
                {
                    box.TextAlignAll = CssProperty<HorizontalAlignment>.FromCssText(Keywords.Start, Map.HorizontalAlignments, HorizontalAlignment.Start);
                    return;
                }

                // The ancestor that sets the value differently from its own parent is where it comes from; if that is not a legacy element, it is inherited.
                if (ancestor.ParentCarrier is { } up && !Equals(ancestor.TextAlignAll.Value, up.TextAlignAll.Value)) return;
            }
        }

        /// <summary>
        /// HTML Standard, rendering: a table's legacy <c>rules</c> attribute, when it is present and not
        /// <c>none</c>, switches the table to the collapsed border model; <c>rules="groups"</c>
        /// specifically also gives every <c>thead</c>/<c>tbody</c> a solid 1px border-block-end, so the
        /// collapsed model draws one line at each row-group boundary (there being nothing after a
        /// <c>tfoot</c> to separate it from). Applied as a presentational hint - same priority as every
        /// other attribute translation, so an author rule on the group itself still overrides it (wpt
        /// css-tables/rules-groups, whose own override rules target exactly these logical properties).
        /// </summary>
        private static void TranslateTableRulesAttribute(HtmlTag tag, StyleCarrier box)
        {
            if (tag.Name.Equals(HtmlConstants.Table, StringComparison.OrdinalIgnoreCase))
            {
                if (tag.TryGetAttribute("rules") is { } rules && !rules.Trim().Equals(Keywords.None, StringComparison.OrdinalIgnoreCase))
                    box.BorderCollapse = CssProperty<BorderCollapseMode>.FromValue(Keywords.Collapse, BorderCollapseMode.Collapse);

                return;
            }

            if (!tag.Name.Equals(HtmlConstants.Thead, StringComparison.OrdinalIgnoreCase)
                && !tag.Name.Equals(HtmlConstants.Tbody, StringComparison.OrdinalIgnoreCase))
                return;

            for (var ancestor = box.ParentCarrier; ancestor is not null; ancestor = ancestor.ParentCarrier)
            {
                if (ancestor.ElementTag is not { } tableTag || !tableTag.Name.Equals(HtmlConstants.Table, StringComparison.OrdinalIgnoreCase))
                    continue;

                if (tableTag.TryGetAttribute("rules") is { } rules && rules.Trim().Equals("groups", StringComparison.OrdinalIgnoreCase))
                {
                    box.BorderBlockEndWidth = "1px";
                    box.BorderBlockEndStyle = Keywords.Solid;
                }

                return;
            }
        }

        /// <summary>
        /// A table that is a child of a <c>&lt;center&gt;</c>, or of an element whose <c>align</c> attribute is <c>center</c>, is centred as a box
        /// (the HTML Standard's rendering section maps these to <c>-webkit-center</c>, which centres a block-level table, not only the text in it).
        /// It is a presentational hint: a table's own <c>align</c> or any author margin wins over it.
        /// </summary>
        private static void CenterTableInLegacyCenteredParent(HtmlTag tag, StyleCarrier box)
        {
            if (!tag.Name.Equals(HtmlConstants.Table, StringComparison.OrdinalIgnoreCase)
                || box.ParentCarrier?.ElementTag is not { } parent
                || (tag.HasAttributes() && tag.Attributes!.ContainsKey(HtmlConstants.Align)))
                return;

            var centered = parent.Name.Equals("center", StringComparison.OrdinalIgnoreCase)
                || (parent.HasAttributes() && parent.Attributes!.TryGetValue(HtmlConstants.Align, out var align)
                    && align.Trim().Equals(HtmlConstants.Center, StringComparison.OrdinalIgnoreCase));

            if (centered) SetHorizontalMargins(box, Keywords.Auto, Keywords.Auto);
        }

        /// <summary>
        /// Translates <c>&lt;br clear&gt;</c>: the HTML Standard's rendering section maps the obsolete attribute to the <c>clear</c> property of the
        /// element, <c>all</c> being <c>both</c>. Any other value maps to nothing.
        /// </summary>
        private static void TranslateBrClear(StyleCarrier box, CssValueParser valueParser, string value)
        {
            var keyword = value.Trim().ToLowerInvariant() switch
            {
                "left" => Keywords.Left,
                "right" => Keywords.Right,
                "all" or "both" => Keywords.Both,
                _ => null
            };

            if (keyword is not null) CssUtils.SetPropertyValue(valueParser, box, "clear", keyword);
        }

        /// <summary>
        /// Translates the <c>align</c> attribute - an <c>img</c> maps it to float/vertical-align, an <c>hr</c> or a
        /// <c>table</c> to the box's own placement, any other element maps it to text-align (or falls back to the
        /// same vertical-align keyword mapping <c>valign</c> uses, for a horizontally-invalid value historically
        /// seen in the wild).
        /// </summary>
        private static void TranslateAlign(HtmlTag tag, StyleCarrier box, string value)
        {
            if (tag.Name.Equals(HtmlConstants.Img, StringComparison.OrdinalIgnoreCase))
                TranslateImgAlign(box, value);
            else if (tag.Name.Equals(HtmlConstants.Hr, StringComparison.OrdinalIgnoreCase))
                TranslateHrAlign(box, value);
            else if (tag.Name.Equals(HtmlConstants.Table, StringComparison.OrdinalIgnoreCase))
                TranslateTableAlign(box, value);
            else
                TranslateGenericAlign(box, value);
        }

        /// <summary>
        /// Translates <c>&lt;hr align&gt;</c>: the HTML Standard maps it to <b>margins</b>, not
        /// <c>text-align</c> - a rule has no inline content for <c>text-align</c> to act on. <c>left</c> is
        /// <c>margin-left: 0; margin-right: auto</c>, <c>right</c> the mirror, and <c>center</c> both
        /// <c>auto</c>.
        /// </summary>
        /// <remarks>
        /// The match is on the exact value, ASCII case-insensitively, with no trimming - <c>" right "</c> does
        /// not match, in the specification or in Blink. Anything else maps to nothing at all, which leaves the
        /// UA sheet's own <c>margin-inline: auto</c> to centre the rule. Physical, not logical: <c>left</c> is the
        /// left in an <c>rtl</c> block too.
        /// </remarks>
        private static void TranslateHrAlign(StyleCarrier box, string value)
        {
            string left, right;

            if (value.Equals(HtmlConstants.Left, StringComparison.OrdinalIgnoreCase))
                (left, right) = ("0", Keywords.Auto);
            else if (value.Equals(HtmlConstants.Right, StringComparison.OrdinalIgnoreCase))
                (left, right) = (Keywords.Auto, "0");
            else if (value.Equals(HtmlConstants.Center, StringComparison.OrdinalIgnoreCase))
                (left, right) = (Keywords.Auto, Keywords.Auto);
            else
                return;

            SetHorizontalMargins(box, left, right);
        }

        /// <summary>
        /// Translates <c>&lt;table align&gt;</c>: the HTML Standard maps it to the table's own placement, never to
        /// <c>text-align</c> - <c>left</c> and <c>right</c> are <c>float: left</c> and <c>float: right</c>, and
        /// <c>center</c> is <c>margin-left: auto; margin-right: auto</c>. The match is on the exact value, ASCII
        /// case-insensitively, with no trimming. The table's own <c>text-align</c> is reset to <c>start</c>, so the text of
        /// its cells is not aligned by the attribute.
        /// </summary>
        /// <remarks>
        /// The reset also stops a <c>text-align</c> the table would inherit from a <c>&lt;td align="center"&gt;</c> or a
        /// <c>&lt;center&gt;</c> around it, which a browser never passes into a table (its legacy alignment is
        /// <c>-webkit-center</c>, which a table does not inherit). Nothing here records whether an inherited
        /// <c>text-align</c> came from such an attribute or from CSS, so a CSS <c>text-align: center</c> on the parent
        /// is reset too, as it always was for a table with an <c>align</c> attribute.
        /// </remarks>
        private static void TranslateTableAlign(StyleCarrier box, string value)
        {
            if (value.Equals(HtmlConstants.Left, StringComparison.OrdinalIgnoreCase))
                box.Float = CssProperty<Floating>.FromValue(Keywords.Left, Floating.Left);
            else if (value.Equals(HtmlConstants.Right, StringComparison.OrdinalIgnoreCase))
                box.Float = CssProperty<Floating>.FromValue(Keywords.Right, Floating.Right);
            else if (value.Equals(HtmlConstants.Center, StringComparison.OrdinalIgnoreCase))
                SetHorizontalMargins(box, Keywords.Auto, Keywords.Auto);
            else
                return;

            box.TextAlignAll = CssProperty<HorizontalAlignment>.FromCssText(Keywords.Start, Map.HorizontalAlignments, HorizontalAlignment.Start);
        }

        private static void SetHorizontalMargins(StyleCarrier box, string left, string right)
        {
            box.MarginLeft = CssKeywordOrValueParser.FromCssText<AutoKeyword, LengthOrCalc>(
                left, Map.AutoKeywords, CssValueParser.TryParseLengthOrCalc, AutoKeyword.Auto);
            box.MarginRight = CssKeywordOrValueParser.FromCssText<AutoKeyword, LengthOrCalc>(
                right, Map.AutoKeywords, CssValueParser.TryParseLengthOrCalc, AutoKeyword.Auto);
        }

        /// <summary>Builds a purely-keyword <c>vertical-align</c> value - the shape every presentational
        /// attribute translation needs, since none of them ever produce a length/percentage.</summary>
        private static CssProperty<CssKeywordOrValue<VerticalAlignment, LengthOrCalc>> VerticalAlignKeyword(
            string cssText, VerticalAlignment keyword) =>
            CssProperty<CssKeywordOrValue<VerticalAlignment, LengthOrCalc>>.FromValue(
                cssText, new CssKeywordOrValue<VerticalAlignment, LengthOrCalc>(keyword, null));

        private static void TranslateImgAlign(StyleCarrier box, string value)
        {
            switch (value)
            {
                case HtmlConstants.Left:
                    box.VerticalAlign = VerticalAlignKeyword(Keywords.Top, VerticalAlignment.Top);
                    box.Float = CssProperty<Floating>.FromValue(Keywords.Left, Floating.Left);
                    break;
                case HtmlConstants.Right:
                    box.VerticalAlign = VerticalAlignKeyword(Keywords.Top, VerticalAlignment.Top);
                    box.Float = CssProperty<Floating>.FromValue(Keywords.Right, Floating.Right);
                    break;
                case HtmlConstants.Bottom:
                    box.VerticalAlign = VerticalAlignKeyword(Keywords.Baseline, VerticalAlignment.Baseline);
                    break;
                case HtmlConstants.Middle:
                    box.VerticalAlign = VerticalAlignKeyword(Keywords.PeachBaselineMiddle, VerticalAlignment.PeachBaselineMiddle);
                    break;
                case HtmlConstants.Top:
                    box.VerticalAlign = VerticalAlignKeyword(Keywords.Top, VerticalAlignment.Top);
                    break;
            }
        }

        private static void TranslateGenericAlign(StyleCarrier box, string value)
        {
            // Compare case-insensitively - legacy markup commonly authors align="LEFT"/"CENTER" etc., and a
            // case-sensitive miss here used to fall into the vertical-align branch below and clobber it.
            var trimmed = value.Trim();
            if (trimmed.Equals(HtmlConstants.Left, StringComparison.OrdinalIgnoreCase)
                || trimmed.Equals(HtmlConstants.Center, StringComparison.OrdinalIgnoreCase)
                || trimmed.Equals(HtmlConstants.Right, StringComparison.OrdinalIgnoreCase)
                || trimmed.Equals(HtmlConstants.Justify, StringComparison.OrdinalIgnoreCase))
                box.TextAlignAll = CssProperty<HorizontalAlignment>.FromCssText(trimmed.ToLower(), Map.HorizontalAlignments, HorizontalAlignment.Start);
            // An unrecognized value must leave the box's already-cascaded vertical-align alone (issue #642)
            // rather than forcing baseline - see the Valign case's own comment above for why the membership
            // check has to happen here instead of relying on FromCssText's fallback.
            else if (Map.VerticalAlignments.ContainsKey(trimmed))
                box.VerticalAlign = CssKeywordOrValueParser.FromCssText<VerticalAlignment, LengthOrCalc>(
                    trimmed, Map.VerticalAlignments, CssValueParser.TryParseLengthOrCalc, VerticalAlignment.Baseline);
        }

        /// <summary>
        /// Translates the <c>border</c> attribute: sets the border width (and, unless "0", a solid
        /// style) on the element itself. For a <c>table</c>, the per-cell 1px solid border cascade
        /// (<see cref="TranslateTableCellAttributes"/>) is applied from each cell's own cascade, not here.
        /// </summary>
        private static void TranslateBorder(HtmlTag tag, StyleCarrier box, string value)
        {
            if (!string.IsNullOrEmpty(value) && value != "0")
                box.BorderLeftStyle = box.BorderTopStyle = box.BorderRightStyle = box.BorderBottomStyle = SolidBorderStyle;
            box.BorderLeftWidth = box.BorderTopWidth = box.BorderRightWidth = box.BorderBottomWidth = TranslateLength(value);

            if (!tag.Name.Equals(HtmlConstants.Table, StringComparison.OrdinalIgnoreCase))
            {
                box.BorderTopStyle = box.BorderLeftStyle = box.BorderRightStyle = box.BorderBottomStyle = SolidBorderStyle;
            }
        }

        /// <summary>
        /// Translates the legacy <c>face</c> attribute (e.g. <c>&lt;font face="Arial, sans-serif"&gt;</c>)
        /// into the same <see cref="StyleCarrier.FontFamily"/>/<see cref="StyleCarrier.FontFamilyList"/> multi-field
        /// write the CSS <c>font-family</c> property's own custom setter performs, resolving against
        /// installed fonts via <see cref="CssValueParser.GetFontFamilyByName"/>.
        /// </summary>
        private static void TranslateFace(StyleCarrier box, CssValueParser valueParser, string value)
        {
            box.FontFamily = valueParser.GetFontFamilyByName(value);
            box.FontFamilyList = value;
        }

        /// <summary>
        /// Translates the <c>size</c> attribute - meaning differs by element: an <c>hr</c>'s <c>size</c>
        /// is its total height, a <c>font</c>'s <c>size</c> is its legacy 1-7 (or relative) font-size scale.
        /// </summary>
        private static void TranslateSize(HtmlTag tag, StyleCarrier box, string value)
        {
            if (tag.Name.Equals(HtmlConstants.Hr, StringComparison.OrdinalIgnoreCase))
                TranslateHrSize(box, value);
            else if (tag.Name.Equals(HtmlConstants.Font, StringComparison.OrdinalIgnoreCase))
                TranslateFontSize(box, value);
        }

        /// <summary>
        /// Translates <c>&lt;hr size&gt;</c>. The attribute is the rule's <i>total</i> height, and the rule
        /// already has a 1px border top and bottom, so a size above 1 is <c>height: size - 2px</c>; at 1 or
        /// below it drops the bottom border instead (<c>border-bottom-width: 0</c>), leaving the single 1px
        /// line that "hairline rule" legacy markup means by it.
        /// </summary>
        /// <remarks>
        /// Parsed the way Blink's <c>HTMLHRElement</c> does (a leading integer: optional whitespace, a sign,
        /// then digits, with trailing text ignored), so <c>"3px"</c>, <c>" 3"</c> and <c>"3.7"</c> are all 3.
        /// Anything with no leading integer is 0 and so behaves like <c>size=1</c> - measured in Chrome for
        /// <c>abc</c>, the empty string and a valueless attribute. The HTML Standard would treat an invalid
        /// value as "no hint"; a document authored against a browser sees the Chrome behaviour, which is what
        /// is reproduced here.
        /// </remarks>
        private static void TranslateHrSize(StyleCarrier box, string value)
        {
            var size = ParseLeadingInteger(value);

            if (size > 1)
                box.Height = string.Format(NumberFormatInfo.InvariantInfo, "{0}px", size - 2);
            else
                box.BorderBottomWidth = "0";
        }

        /// <summary>
        /// The integer a string starts with: leading ASCII white space, an optional sign, then digits, with
        /// anything after them ignored; 0 when there are none. Saturates rather than overflowing.
        /// </summary>
        private static long ParseLeadingInteger(string value)
        {
            var i = 0;
            while (i < value.Length && value[i] is ' ' or '\t' or '\n' or '\f' or '\r') i++;

            var negative = false;
            if (i < value.Length && value[i] is '+' or '-')
            {
                negative = value[i] == '-';
                i++;
            }

            long result = 0;
            while (i < value.Length && value[i] is >= '0' and <= '9')
            {
                result = Math.Min(result * 10 + (value[i] - '0'), int.MaxValue);
                i++;
            }

            return negative ? -result : result;
        }

        private static void TranslateFontSize(StyleCarrier box, string value)
        {
            // HTML's legacy <font size> is a "1"-"7" (or "+N"/"-N" relative) scale, never
            // a CSS keyword or length - there is no translation table for it here, so a
            // real-world value never validates against either side of FontSize's grammar.
            // FromCssText's own fallback always assigns *something* (unlike a raw string
            // assignment, which just held the unrecognized text for later, equally-inert,
            // downstream failure), so skip the assignment entirely when the value doesn't
            // validate - leaving whatever the cascade already produced in place, per how
            // browsers generally treat an unrecognized presentational-attribute value
            // (same convention as the valign/align attribute's own accepted gap, issue
            // #642) - rather than silently forcing every <font size="N"> to "medium".
            var trimmed = value.Trim();
            if (Map.FontSizeKeywords.ContainsKey(trimmed) || CssValueParser.TryParseLengthOrCalc(trimmed, out _))
            {
                box.FontSize = CssKeywordOrValueParser.FromCssText<FontSizeKeyword, LengthOrCalc>(
                    value, Map.FontSizeKeywords, CssValueParser.TryParseLengthOrCalc, FontSizeKeyword.Medium);
            }
        }

        /// <summary>
        /// Resolves the HTML Standard's "auto" directionality state - both an explicit <c>dir="auto"</c>
        /// and a &lt;bdi&gt; element's implicit default when it carries no <c>dir</c> attribute of its own
        /// - to a literal <c>ltr</c>/<c>rtl</c> value written back onto the element (<see cref="HtmlTag.SetAttribute"/>),
        /// so it rides the same UA-stylesheet <c>[dir]</c> attribute-selector rules every other
        /// <c>dir</c> value does (<see cref="CssDefaults.DefaultStyleSheet"/>).
        /// </summary>
        private static void ResolveAutoDirectionality(CssBox box)
        {
            if (box.HtmlTag is { } tag && NeedsAutoDirectionalityResolution(tag))
            {
                tag.SetAttribute(HtmlConstants.Dir, BidiDirectionalityResolver.FindFirstStrongDirection(box) ?? Keywords.Ltr);
            }

            foreach (var child in box.Boxes)
            {
                ResolveAutoDirectionality(child);
            }
        }

        /// <summary>
        /// True for an element in the HTML Standard's "auto" directionality state: an explicit
        /// <c>dir="auto"</c>; a &lt;bdi&gt; element with no <c>dir</c> attribute at all (its default); or
        /// a &lt;bdi&gt; element whose <c>dir</c> attribute is present but invalid (unlike every other
        /// element, whose invalid-value default state is <c>ltr</c>, &lt;bdi&gt;'s is <c>auto</c>).
        /// </summary>
        internal static bool NeedsAutoDirectionalityResolution(HtmlTag tag)
        {
            var dirAttr = tag.TryGetAttribute(HtmlConstants.Dir);
            var isBdi = tag.Name.Equals(HtmlConstants.Bdi, StringComparison.OrdinalIgnoreCase);

            if (dirAttr is null) return isBdi;
            if (dirAttr.Equals(Keywords.Auto, StringComparison.OrdinalIgnoreCase)) return true;

            return isBdi
                && !dirAttr.Equals(Keywords.Ltr, StringComparison.OrdinalIgnoreCase)
                && !dirAttr.Equals(Keywords.Rtl, StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsCanvas(HtmlTag tag) => tag.Name.Equals("canvas", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Converts an HTML length into a Css length
        /// </summary>
        /// <param name="htmlLength"></param>
        /// <returns></returns>
        private static string TranslateLength(string htmlLength)
        {
            var len = new CssLength(htmlLength);

            return len.HasError ? string.Format(NumberFormatInfo.InvariantInfo, "{0}px", htmlLength) : htmlLength;
        }

        /// <summary>
        /// Whether <paramref name="tag"/> is a <c>td</c> or <c>th</c> of a document in quirks mode whose <c>width</c> attribute parses (HTML Standard
        /// 2.3.4.4, "rules for parsing dimension values") to a length rather than a percentage or an error.
        /// </summary>
        private static bool IsQuirksCellWithLengthWidth(HtmlTag tag, StyleCarrier box)
        {
            if (!(tag.Name.Equals("td", StringComparison.OrdinalIgnoreCase) || tag.Name.Equals("th", StringComparison.OrdinalIgnoreCase))
                || box.HtmlContainer?.DocumentMode != DocumentMode.Quirks)
                return false;

            var digits = (tag.TryGetAttribute("width") ?? "").AsSpan().Trim();
            if (digits.IsEmpty || !char.IsAsciiDigit(digits[0])) return false;

            // The number, then anything but a percent sign: a percentage is not a length.
            var end = 0;
            while (end < digits.Length && (char.IsAsciiDigit(digits[end]) || digits[end] == '.')) end++;
            return end >= digits.Length || digits[end] != '%';
        }

        /// <summary>
        /// Translates the table-level <c>border</c> and <c>cellpadding</c> attributes onto a <c>td</c>/<c>th</c> box, the
        /// way the HTML Standard maps them: as presentational hints of the cell, from the nearest ancestor <c>table</c>.
        /// </summary>
        /// <remarks>
        /// Runs from the cell's own cascade, at the step where every other presentational hint is applied (after the UA
        /// sheet, before the author rules), so any author declaration on the cell - a stylesheet rule or its own
        /// <c>style</c> - beats the hint, as it does in a browser: <c>&lt;table cellpadding="0"&gt;</c> with
        /// <c>&lt;td style="padding: 30px 25px"&gt;</c> keeps its 30px and 25px, which is what an HTML email relies on.
        /// An earlier version wrote the hints from a pass after the whole cascade, which overwrote the author's value.
        /// It could not run from the table's own cascade either (the cell's own, still-pending, cascade would reset
        /// what was written - issue #636); from the cell's own cascade the defaulting step has already run.
        /// A <c>th</c> counts as a cell, like a <c>td</c>.
        /// </remarks>
        private static void TranslateTableCellAttributes(StyleCarrier cell)
        {
            if (cell.ElementTag is not { } tag
                || !(tag.Name.Equals(HtmlConstants.Td, StringComparison.OrdinalIgnoreCase)
                    || tag.Name.Equals(HtmlConstants.Th, StringComparison.OrdinalIgnoreCase)))
                return;

            var table = cell.ParentCarrier;
            while (table is not null
                && !(table.ElementTag is { } tableTag && tableTag.Name.Equals(HtmlConstants.Table, StringComparison.OrdinalIgnoreCase)))
                table = table.ParentCarrier;

            if (table?.ElementTag is not { } tableElement) return;

            var border = tableElement.TryGetAttribute(HtmlConstants.Border);
            if (!string.IsNullOrEmpty(border) && border != "0")
            {
                cell.BorderLeftStyle = cell.BorderTopStyle = cell.BorderRightStyle = cell.BorderBottomStyle = SolidBorderStyle;
                cell.BorderLeftWidth = cell.BorderTopWidth = cell.BorderRightWidth = cell.BorderBottomWidth = "1px";
            }

            var cellpadding = tableElement.TryGetAttribute(HtmlConstants.Cellpadding);
            if (!string.IsNullOrEmpty(cellpadding))
            {
                var length = TranslateLength(cellpadding);
                cell.PaddingLeft = cell.PaddingTop = cell.PaddingRight = cell.PaddingBottom = length;
            }
        }

        /// <summary>
        /// Go over all the text boxes (boxes that have some text that will be rendered) and
        /// remove all boxes that have only white-spaces but are not 'preformatted' so they do not effect
        /// the rendered html.
        /// </summary>
        /// <param name="box">the current box to correct its sub-tree</param>
        private static void CorrectTextBoxes(CssBox box)
        {
            var children = box.Boxes;

            // Boxes this pass drops are only marked: List.RemoveAt shifts the whole tail each time, which for a parent with
            // thousands of whitespace-only text children (a large <math>, a pretty-printed table) was the cost of the pass. The
            // loop runs from the end, so a removal is always above the box being decided and the live list below it is the
            // original one; `nextLive` is the nearest live box above (the one the old code reached as Boxes[i + 1]) and
            // `liveCount` what Boxes.Count was after the removals so far. The marked boxes are compacted out once at the end.
            bool[]? removed = null;
            var removedCount = 0;
            var nextLive = -1;

            for (var i = children.Count - 1; i >= 0; i--)
            {
                var childBox = children[i];
                var liveCount = children.Count - removedCount;

                // A display:none subtree (e.g. <style>/<script>/<head> under the UA stylesheet) is
                // never laid out or painted, so generating its pseudo-content and word-splitting its
                // text is pure waste - for a document with a large embedded <style>/<script> payload,
                // it is the dominant cost of parsing the document at all. Leave the subtree exactly as
                // HTML parsing produced it; nothing downstream reads it (layout/paint already skip
                // display:none via this same check in a dozen places across CssBox.cs).
                if (childBox.DerivedStyle.ActualDisplay == Keywords.None)
                {
                    nextLive = i;
                    continue;
                }

                CssContentEngine.ApplyContent(childBox);

                // CssBidiParagraphResolver.AssignBidiLevels's own whole-tree walk (CascadeApplyStyles's
                // later, dedicated pass) runs before this method - childBox's generated content (a
                // ::before/::after/::marker box) exists by then but is still textless, so that walk
                // can't assign it real bidi levels. Now that ApplyContent just gave it real text,
                // resolve it (see that method's own remarks) before ParseToWords runs on it below.
                CssBidiParagraphResolver.ResolveOwnTextAsParagraph(childBox);

                if (childBox is CssBoxMarker markerBox)
                {
                    markerBox.ResolveDefaultContent();
                }

                // Per CSS2.1 §12.1/CSS Content Level 3, "normal" computes to "none" for ::before/::after
                // specifically - no box is generated at all, not merely an empty one. Without this, a
                // ::before/::after matched only by a rule that never sets `content` (e.g. PeachPDF's own
                // default UA stylesheet's blanket ":before, :after { white-space: pre-line }" in
                // CssDefaults.cs, which matches every element) leaves a real, empty, Display:inline
                // CssBox on every element in every document - defeating any "this box has no real
                // content" check elsewhere that inspects Boxes (e.g. CssBox.ActsAsInline's guard against
                // misclassifying a genuinely empty block box as an inline-only wrapper, which broke
                // Acid2's own "#eyes-c" - a plain empty block meant to paint bottom-most per Appendix E -
                // into painting in the wrong stacking pass entirely).
                if ((childBox.IsBeforePseudoElement || childBox.IsAfterPseudoElement)
                    && childBox.Content is Keywords.None or Keywords.Normal
                    && childBox.ContentImage is null)
                {
                    (removed ??= new bool[children.Count])[i] = true;
                    removedCount++;
                    continue;
                }

                if (childBox.Text != null)
                {
                    // is the box has text - a non-breaking space (U+00A0) is significant CSS content,
                    // never meaningless inter-tag whitespace, even though .NET's IsNullOrWhiteSpace
                    // treats it the same as an ordinary collapsible space.
                    var keepBox = !HtmlUtils.IsNullOrCollapsibleWhitespace(childBox.Text);

                    // A ::before/::after box's presence is governed entirely by whether its selector
                    // matched (CssData.DoesSelectorMatch synthesizes it as a match side effect) and by
                    // its own `content` value - never by these whitespace-collapse heuristics, which
                    // exist for ordinary anonymous DOM text nodes. Without this, a pseudo-element box
                    // whose `content` resolves to the empty string (a real, common pattern for a
                    // border/background-only generated box, e.g. Acid2's
                    // ".nose div div:before { content: ''; ...border/background... }") looks exactly
                    // like meaningless inter-tag whitespace to every check below and gets deleted before
                    // it's ever laid out or painted.
                    keepBox = keepBox || childBox.IsBeforePseudoElement || childBox.IsAfterPseudoElement;

                    // if the box is a br
                    keepBox = keepBox || childBox.IsBrElement;

                    // is the box is pre-formatted
                    keepBox = keepBox || childBox.PreservesSpaces;

                    // is the box is only one in the parent
                    keepBox = keepBox || liveCount == 1;

                    // is it a whitespace between two inline (or table-internal) boxes. CSS2.1 §17.2.1 rule
                    // 1.4 only removes a whitespace-only anonymous inline box when BOTH its immediate
                    // siblings are internal table boxes or 'table-caption' (it would otherwise survive
                    // rules 2.x/3.x as a stray non-cell child of the row/table they build); an ordinary
                    // inline box next to a misparented table-cell about to be wrapped into its own
                    // anonymous row/table is not an internal table box, so the whitespace next to it must
                    // stay, exactly as it would next to any other inline sibling.
                    keepBox = keepBox || (i > 0 && nextLive >= 0
                        && IsWhitespaceNeighborKeepWorthy(children[i - 1]) && IsWhitespaceNeighborKeepWorthy(children[nextLive])
                        && !(IsInternalTableBoxOrCaption(children[i - 1]) && IsInternalTableBoxOrCaption(children[nextLive])));

                    // is first/last box where is in inline box and it's next/previous box is inline
                    keepBox = keepBox || (i == 0 && liveCount > 1 && children[nextLive].IsInline && box.IsInline) || (nextLive < 0 && liveCount > 1 && children[i - 1].IsInline && box.IsInline);

                    if (keepBox)
                    {
                        // valid text box, parse it to words
                        childBox.ParseToWords();
                    }
                    else
                    {
                        // remove text box that has no 
                        (removed ??= new bool[children.Count])[i] = true;
                        removedCount++;
                        continue;
                    }
                }
                else
                {
                    // recursive
                    CorrectTextBoxes(childBox);
                }

                nextLive = i;
            }

            if (removed is null) return;

            var write = 0;
            for (var read = 0; read < children.Count; read++)
            {
                if (!removed[read]) children[write++] = children[read];
            }

            children.RemoveRange(write, children.Count - write);
        }

        /// <summary>
        /// Go over all word-based replaced-element boxes (&lt;img&gt;, inline &lt;svg&gt;) and if
        /// their display style is set to block, put them inside another block but set them back to
        /// inline - both box types represent themselves as a single atomic word in the normal inline
        /// layout algorithm, which can't itself be a block-level box directly. A direct child of a
        /// flex or grid container is left as it is: it is an item, already blockified by
        /// <see cref="NormalizeFlexOrGridItem"/>, and a wrapper would become the item in its place.
        /// </summary>
        /// <param name="box">the current box to correct its sub-tree</param>
        private static void CorrectReplacedElementBoxes(CssBox box)
        {
            // Inline <svg>/<math> are foreign content: their descendants are read directly by
            // SvgTreeBuilder/MathTreeBuilder and are never laid out as HTML boxes, so HTML box-tree
            // normalization must not descend into (and restructure) them. See CssBoxSvg / issue #159.
            if (box is CssBoxSvg or CssBoxMath) return;
            for (int i = box.Boxes.Count - 1; i >= 0; i--)
            {
                var childBox = box.Boxes[i];
                if (childBox is CssBoxImage or CssBoxSvg && childBox.DerivedStyle.ActualDisplay == Keywords.Block
                    && !IsFlexOrGridContainer(box))
                {
                    var block = CssBox.CreateBlock(childBox.ParentBox!, null, childBox);
                    block.IsReplacedBlockWrapper = true;
                    childBox.ParentBox = block;
                    childBox.SetGeneratedDisplay(CssProperty<DisplayMode>.FromValue(Keywords.Inline, DisplayMode.Inline));
                }
                else
                {
                    // recursive
                    CorrectReplacedElementBoxes(childBox);
                }
            }
        }

        /// <summary>
        /// Whether <paramref name="box"/> is a flex or grid container, i.e. its in-flow children are items.
        /// </summary>
        private static bool IsFlexOrGridContainer(CssBox box) =>
            box.Display.Value is DisplayMode.Flex or DisplayMode.InlineFlex or DisplayMode.Grid or DisplayMode.InlineGrid
                or DisplayMode.GridLanes or DisplayMode.InlineGridLanes;

        /// <summary>
        /// Correct the DOM tree recursively by replacing  "br" html boxes with anonymous blocks that respect br spec.<br/>
        /// If the "br" tag is after inline box then the anon block will have zero height only acting as newline,
        /// but if it is after block box then it will have min-height of the font size so it will create empty line.
        /// </summary>
        /// <param name="box">the current box to correct its sub-tree</param>
        private static void CorrectLineBreaksBlocks(CssBox box)
        {
            // Inline <svg>/<math> are foreign content: their descendants are read directly by
            // SvgTreeBuilder/MathTreeBuilder and are never laid out as HTML boxes, so HTML box-tree
            // normalization must not descend into (and restructure) them. See CssBoxSvg / issue #159.
            if (box is CssBoxSvg or CssBoxMath) return;
            foreach (var childBox in box.Boxes)
            {
                CorrectLineBreaksBlocks(childBox);
            }

            if (!box.IsBrElement)
            {
                return;
            }

            var previousSibling = DomUtils.GetPreviousSibling(box);

            if (previousSibling is null or { IsBlock: true })
            {
                var nextSibling = DomUtils.GetFollowingSiblings(box, b => b is { IsInline: true, IsBrElement: false }, true).FirstOrDefault();

                if (nextSibling is null)
                {
                    box.Text = "\n";
                    box.ParseToWords();
                }
            }
        }

        /// <summary>
        /// Correct DOM tree if there is block boxes that are inside inline blocks.<br/>
        /// Need to rearrange the tree so block box will be only the child of other block box.
        /// </summary>
        /// <param name="box">the current box to correct its sub-tree</param>
        /// <param name="inspectInlineBlockFormattingContext">whether <paramref name="box"/> is itself an
        /// inline-block whose independent formatting context must be inspected rather than treated as
        /// opaque to an ancestor's inline flow</param>
        private static void CorrectBlockInsideInline(CssBox box, bool inspectInlineBlockFormattingContext = false)
        {
            // Inline <svg>/<math> are foreign content: their descendants are read directly by
            // SvgTreeBuilder/MathTreeBuilder and are never laid out as HTML boxes, so HTML box-tree
            // normalization must not descend into (and restructure) them. See CssBoxSvg / issue #159.
            if (box is CssBoxSvg or CssBoxMath) return;
            try
            {
                // A flex or grid container's children are items, not an inline run (css-flexbox-1 §4,
                // css-grid-2 §6), so there is no block-inside-inline to split at this level: treating
                // <span><h4/><p/></span> items as one run hoisted their block children up to become
                // the items themselves. Each child is still corrected as its own formatting context.
                if (box.Display.Value is DisplayMode.Flex or DisplayMode.InlineFlex
                    or DisplayMode.Grid or DisplayMode.InlineGrid
                    or DisplayMode.GridLanes or DisplayMode.InlineGridLanes)
                {
                    foreach (var item in box.Boxes)
                    {
                        CorrectBlockInsideInline(item, item.DerivedStyle.ActualDisplay == Keywords.InlineBlock);
                    }

                    return;
                }

                if (DomUtils.ContainsInlinesOnly(box) && !ContainsInlinesOnlyDeep(box, inspectInlineBlockFormattingContext))
                {
                    var tempRightBox = CorrectBlockInsideInlineImp(box);
                    while (tempRightBox != null)
                    {
                        // loop on the created temp right box for the fixed box until no more need (optimization remove recursion)
                        CssBox? newTempRightBox = null;
                        if (DomUtils.ContainsInlinesOnly(tempRightBox) && !ContainsInlinesOnlyDeep(tempRightBox))
                            newTempRightBox = CorrectBlockInsideInlineImp(tempRightBox);

                        tempRightBox.ParentBox!.SetAllBoxes(tempRightBox);
                        tempRightBox.ParentBox = null;
                        tempRightBox = newTempRightBox;
                    }
                }

                if (DomUtils.ContainsInlinesOnly(box))
                {
                    CorrectBlockInsideInlineBlockFormattingContexts(box);
                    return;
                }

                foreach (var childBox in box.Boxes)
                {
                    CorrectBlockInsideInline(childBox,
                        childBox.DerivedStyle.ActualDisplay == Keywords.InlineBlock);
                }
            }
            catch (Exception ex) when (ex is not SynchronousOnlyViolationException)
            {
                if (box.HtmlContainer is { } container)
                    throw container.RenderError(HtmlRenderErrorType.HtmlParsing, "Failed in block inside inline box correction", ex);
            }
        }

        /// <summary>
        /// Continues block-in-inline normalization inside inline-block descendants without treating
        /// their contents as part of the surrounding inline formatting context. Atomic inlines are opaque
        /// to <see cref="ContainsInlinesOnlyDeep(CssBox, bool)"/> for their ancestors, but an inline-block
        /// is itself a block container whose independent contents still need this normalization. The other
        /// atomic displays keep their own flex/grid/table item-generation rules in charge.
        /// </summary>
        private static void CorrectBlockInsideInlineBlockFormattingContexts(CssBox box)
        {
            foreach (var child in box.Boxes)
            {
                if (child is CssBoxImage or CssBoxSvg or CssBoxMath) continue;

                if (IsAtomicInlineLevel(child))
                {
                    if (child.DerivedStyle.ActualDisplay is Keywords.InlineBlock or Keywords.InlineTable)
                    {
                        CorrectBlockInsideInline(child, inspectInlineBlockFormattingContext: true);
                    }
                }
                else if (child.IsInline)
                {
                    CorrectBlockInsideInlineBlockFormattingContexts(child);
                }
                else if (child.IsFloated || child.IsAbsolutelyPositioned)
                {
                    // An absolutely positioned child is here for the float's reason (#1299).
                    // A float joins ContainsInlinesOnly's own shallow test (issue #1038: DomUtils.
                    // ContainsInlinesOnly, which is what routes this box here at all), so the ordinary
                    // per-child recursion in CorrectBlockInsideInline's ELSE branch - the one every other
                    // block-level child reaches - never runs for it here; this is the one place left that
                    // still visits every child of an inlines-only box. Without this arm a float's own
                    // "block inside inline" problem (e.g. <div style="float:left"><span><div>...</div>
                    // </span></div>) was never corrected at all, neither here nor by the generic recursion,
                    // since ContainsInlinesOnly(box) being true short-circuits that recursion entirely.
                    // Not `inspectInlineBlockFormattingContext: true` - that flag is inline-block's own
                    // opaque-boundary rule and does not apply to a float, matching the ordinary top-level
                    // recursion's own (default-false) call for a plain block child.
                    CorrectBlockInsideInline(child);
                }
            }
        }

        /// <summary>
        /// Rearrange the DOM of the box to have block box with boxes before the inner block box and after.
        /// </summary>
        /// <param name="box">the box that has the problem</param>
        private static CssBox? CorrectBlockInsideInlineImp(CssBox box)
        {
            if (box.DerivedStyle.ActualDisplay == Keywords.Inline)
            {
                box.IsInlineBoxSplitByBlock = true;
                box.SetGeneratedDisplay(CssProperty<DisplayMode>.FromValue(Keywords.Block, DisplayMode.Block));
            }

            if (box.Boxes.Count > 1 || box.Boxes[0].Boxes.Count > 1)
            {
                var leftBlock = CssBox.CreateBlock(box);

                while (ContainsInlinesOnlyDeep(box.Boxes[0]))
                    box.Boxes[0].ParentBox = leftBlock;
                leftBlock.SetBeforeBox(box.Boxes[0]);

                var splitBox = box.Boxes[1];
                splitBox.ParentBox = null;

                CorrectBlockSplitBadBox(box, splitBox, leftBlock);

                // remove block that did not get any inner elements
                if (leftBlock.Boxes.Count < 1)
                    leftBlock.ParentBox = null;

                int minBoxes = leftBlock.ParentBox != null ? 2 : 1;
                if (box.Boxes.Count <= minBoxes) return null;
                // create temp box to handle the tail elements and then get them back so no deep hierarchy is created
                var tempRightBox = CssBox.CreateBox(box, null, box.Boxes[minBoxes]);
                while (box.Boxes.Count > minBoxes + 1)
                    box.Boxes[minBoxes + 1].ParentBox = tempRightBox;

                return tempRightBox;
            }
            else if (box.Boxes[0].DerivedStyle.ActualDisplay == Keywords.Inline)
            {
                box.Boxes[0].IsInlineBoxSplitByBlock = true;
                box.Boxes[0].SetGeneratedDisplay(CssProperty<DisplayMode>.FromValue(Keywords.Block, DisplayMode.Block));
            }

            return null;
        }

        /// <summary>
        /// Split bad box that has inline and block boxes into two parts, the left - before the block box
        /// and right - after the block box.
        /// </summary>
        /// <param name="parentBox">the parent box that has the problem</param>
        /// <param name="badBox">the box to split into different boxes</param>
        /// <param name="leftBlock">the left block box that is created for the split</param>
        private static void CorrectBlockSplitBadBox(CssBox parentBox, CssBox badBox, CssBox leftBlock)
        {
            CssBox? leftbox = null;
            // An absolutely positioned child goes to the left piece with the inline content around it
            // rather than being taken as the block the inline is split at, so it stays inside the inline
            // (and that inline stays its containing block).
            while (badBox.Boxes[0].IsInline && ContainsInlinesOnlyDeep(badBox.Boxes[0])
                   || badBox.Boxes[0].IsAbsolutelyPositioned)
            {
                if (leftbox == null)
                {
                    // if there is no elements in the left box there is no reason to keep it
                    leftbox = CssBox.CreateBox(leftBlock, badBox.HtmlTag);
                    leftbox.InheritStyle(badBox, true);
                }
                badBox.Boxes[0].ParentBox = leftbox;
            }

            var splitBox = badBox.Boxes[0];
            if (!ContainsInlinesOnlyDeep(splitBox))
            {
                CorrectBlockSplitBadBox(parentBox, splitBox, leftBlock);
                splitBox.ParentBox = null;
            }
            else
            {
                splitBox.ParentBox = parentBox;
            }

            if (badBox.Boxes.Count > 0)
            {
                CssBox rightBox;
                if (splitBox.ParentBox != null || parentBox.Boxes.Count < 3)
                {
                    rightBox = CssBox.CreateBox(parentBox, badBox.HtmlTag);
                    rightBox.InheritStyle(badBox, true);
                    rightBox.SplitInlineLeading = badBox.SplitInlineLeading ?? leftbox ?? leftBlock;

                    // Right after the block that was split at, which is index 1 unless the recursion above already hoisted the block (and
                    // its own pieces) into the parent: then the pieces are in source order after it and the right piece belongs at the end.
                    if (parentBox.Boxes.Count > 2 && splitBox.ParentBox != null)
                        rightBox.SetBeforeBox(parentBox.Boxes[1]);

                    if (splitBox.ParentBox != null)
                        splitBox.SetBeforeBox(rightBox);
                }
                else
                {
                    rightBox = parentBox.Boxes[2];
                }

                rightBox.SetAllBoxes(badBox);
            }
            else if (splitBox.ParentBox != null && parentBox.Boxes.Count > 1)
            {
                splitBox.SetBeforeBox(parentBox.Boxes[1]);
                if (splitBox.HtmlTag is { Name: "br" } && (leftbox != null || leftBlock.Boxes.Count > 1))
                    splitBox.SetGeneratedDisplay(CssProperty<DisplayMode>.FromValue(Keywords.Inline, DisplayMode.Inline));
            }
        }

        /// <summary>
        /// Gives every <c>details</c> element the box the HTML Standard's rendering section gives it: a block around everything after its first
        /// <c>summary</c> (the second slot of its shadow tree, <c>::details-content</c>), which does not render its contents while the element is closed.
        /// The contents of a closed one are made <c>display: none</c> here, after the cascade, rather than by a style rule: the Standard hides them with
        /// <c>content-visibility: hidden</c> on that box, so no <c>display</c> value an author gives the content can show it (a panel written <c>display: flex</c>
        /// is as hidden as one left alone). A second <c>summary</c> is content, as in the Standard, and is hidden with the rest.
        /// </summary>
        /// <summary>
        /// <c>content-visibility: hidden</c> (css-contain-2 §4): the element skips its contents - everything under it, generated content included, is left out
        /// as if it were <c>display: none</c> - while the element itself stays, with the size containment the value implies (and so the height of an empty
        /// box, or its <c>contain-intrinsic-size</c>). Contents that are skipped do not take part in layout, painting, hit testing, the accessibility tree or the
        /// text of the document. It does not apply where containment cannot (a non-atomic inline, an internal table box, a box with no principal box).
        /// </summary>
        /// <remarks>
        /// Closed <c>&lt;details&gt;</c> reaches the same result by another path (<see cref="WrapDetailsContents"/>). <c>content-visibility: auto</c> skips only
        /// what is not relevant to the user, which in a paged document is nothing: every page is shown. In a screen document that skips what is off screen
        /// (<see cref="HtmlDocumentOptions.SkipOffscreenContent"/>) the set of elements that are relevant is kept on the container and this runs again over a
        /// reparse whenever it changes.
        /// </remarks>
        private static void SkipHiddenContents(CssBox box)
        {
            if (box is CssBoxSvg or CssBoxMath) return;

            if (box.ContentVisibility is { Length: > 0 } visibility && DomUtils.AppliesLayoutContainment(box))
            {
                var skipped = visibility.Equals(Keywords.Hidden, StringComparison.OrdinalIgnoreCase);

                // auto skips what is not relevant to the user, which a document set up to say so (a screen one whose host reports a viewport) keeps track of by
                // the element's place in the source; every other document shows all of it.
                if (!skipped && visibility.Equals(Keywords.Auto, StringComparison.OrdinalIgnoreCase)
                    && box.HtmlContainer is { SkipOffscreenContent: true } container && box.HtmlTag is { } tag
                    && !(tag.Node is { } autoNode && container.RelevantAutoElements.Contains(autoNode)))
                {
                    skipped = true;
                    box.AutoSkipped = true;
                }

                if (skipped)
                {
                    foreach (var child in box.Boxes)
                        child.SetGeneratedDisplay(CssProperty<DisplayMode>.FromValue(Keywords.None, DisplayMode.None));

                    return;
                }
            }

            foreach (var child in box.Boxes.ToList())
                SkipHiddenContents(child);
        }

        private static void WrapDetailsContents(CssBox box)
        {
            if (box is CssBoxSvg or CssBoxMath) return;

            if (box.HtmlTag is { } tag && tag.Name.Equals("details", StringComparison.OrdinalIgnoreCase) && !box.Boxes.Any(b => b.IsDetailsContent))
            {
                var summary = box.Boxes.FirstOrDefault(b => b.HtmlTag is { } t && t.Name.Equals("summary", StringComparison.OrdinalIgnoreCase));
                var content = box.Boxes.Where(b => !ReferenceEquals(b, summary)).ToList();
                if (content.Count > 0)
                {
                    var slot = CssBox.CreateBlock(box);
                    slot.IsDetailsContent = true;
                    var closed = !tag.HasAttribute("open");
                    foreach (var child in content)
                    {
                        child.ParentBox = slot;
                        if (closed)
                            child.SetGeneratedDisplay(CssProperty<DisplayMode>.FromValue(Keywords.None, DisplayMode.None));
                    }
                }
            }

            foreach (var child in box.Boxes.ToList())
                WrapDetailsContents(child);
        }

        /// <summary>
        /// Makes block boxes be among only block boxes and all inline boxes have block parent box.<br/>
        /// Inline boxes should live in a pool of Inline boxes only so they will define a single block.<br/>
        /// At the end of this process a block box will have only block siblings and inline box will have
        /// only inline siblings.
        /// </summary>
        /// <param name="box">the current box to correct its sub-tree</param>
        private static void CorrectInlineBoxesParent(CssBox box)
        {
            // Inline <svg>/<math> are foreign content: their descendants are read directly by
            // SvgTreeBuilder/MathTreeBuilder and are never laid out as HTML boxes, so HTML box-tree
            // normalization must not descend into (and restructure) them. See CssBoxSvg / issue #159.
            if (box is CssBoxSvg or CssBoxMath) return;

            // A multi-column container holding nothing but inline content gets the wrapper an inline run
            // gets elsewhere, though its own children do not vary: CssBox.LayoutContents would otherwise
            // read the box as inlines-only and send it to CreateLineBoxes, which knows nothing of columns,
            // so the text runs as one column across the full measure instead of being fragmented across
            // the column boxes (css-multicol-1 §3). Widening that dispatch instead does not work: the
            // columns engine fragments block-level content, and handed a box of bare inline content it
            // drops words outright. The wrapper gives it the shape it needs.
            //
            // A float joins the wrapped run, as it does in any block (CSS 2.1 §9.2.1.1), so it is placed beside the
            // text in the same inline flow. A box holding only floats is not wrapped: it already reaches the engine
            // (see CssBox's float disjunct). Nor is a scroll container whose height is bounded: the columns engine
            // skips words when it fills columns of a bounded height, so such a box keeps the inline flow it had.
            // Nor does one holding a float inside a table cell: a float that spans the page, or is wider than a column,
            // leaves the lines after it past the page foot or past the cell, and the words there are lost. That keeps the
            // inline flow it had until the columns engine places them (see the accepted gap).
            // Nor under a vertical
            // writing mode: measured on a 225pt x 90pt `vertical-rl; column-count: 2` box holding one run
            // of text, CreateVerticalLineBoxes keeps the content inside the box (72pt x 58pt), while the
            // columns engine stacks it into a single 511pt run that leaves the box entirely.
            var wrapsInlineRunForColumns =
                box.EstablishesMultiColumnContext
                && box.Boxes.Count > 0
                && DomUtils.ContainsInlinesOnly(box)
                && box.Boxes.Any(b => !b.IsFloated && !b.IsAbsolutelyPositioned && JoinsTheInlineRun(b))
                && !box.WritingMode.Value.IsVertical()
                && !(box.Boxes.Any(b => b.IsFloated) && IsInsideTableCell(box));

            // A flex or grid container establishes no inline formatting context, so CSS 2.1 §9.2.1.1's
            // anonymous block box — a *block container* rule — must not be created inside one. Each child
            // becomes an item instead (css-flexbox-1 §4 / css-grid-2 §6), and only a contiguous run of
            // child *text* gets an anonymous wrapper, which WrapFlexOrGridTextSequences produces below.
            //
            // Wrapping here silently swallowed an item: a container mixing block-level and inline-level
            // children put the inline ones inside an auto-sized anonymous block, and that wrapper — not the
            // child — became the item, so the child's own width/height sized nothing. Charts.css's area and
            // line charts are exactly that shape (an inline `td::after` spacer beside a `display: flex`
            // `.data` label), and every data label collapsed onto the chart baseline instead of sitting at
            // its data point. Recursion below is unaffected: the children's own subtrees still normalize.
            if (IsFlexOrGridContainer(box))
            {
                WrapFlexOrGridTextSequences(box);
            }
            else if (ContainsVariantBoxes(box) || wrapsInlineRunForColumns)
            {
                // In a multi-column container a float that opens a run stays a child of the container: it then continues in
                // the next column as a block does (css-break-3 §4), which a float inside the run's anonymous block cannot -
                // the resume record would name that block, and the text after the float with it (#2312). A float after the
                // run's first text still joins the run, where it sits beside the line it follows.
                var inMultiColumn = box.EstablishesMultiColumnContext;

                for (int i = 0; i < box.Boxes.Count; i++)
                {
                    if (inMultiColumn && box.Boxes[i].IsFloated && !CssBox.IsOutsideMarker(box.Boxes[i]))
                    {
                        continue;
                    }

                    if (JoinsTheInlineRun(box.Boxes[i]))
                    {
                        var newbox = CssBox.CreateBlock(box, null, box.Boxes[i++]);
                        newbox.IsInlineRunWrapper = true;
                        while (i < box.Boxes.Count && JoinsTheInlineRun(box.Boxes[i]))
                        {
                            box.Boxes[i].ParentBox = newbox;
                        }
                    }
                }
            }

            if (!DomUtils.ContainsInlinesOnly(box))
            {
                foreach (var childBox in box.Boxes)
                {
                    CorrectInlineBoxesParent(childBox);
                }
            }
            else
            {
                CorrectInlineParentsInsideInlineBlockFormattingContexts(box);
            }
        }

        /// <summary>
        /// Finds inline-block descendants hidden behind an otherwise all-inline ancestor chain and
        /// normalizes their contents as separate formatting contexts. Without this continuation,
        /// an inline-block that is itself one item in an inline run is never visited: mixed children such
        /// as <c>&lt;b style="display:block"&gt;title&lt;/b&gt;trailing text</c> retain the trailing text as a
        /// bare inline child, and block-child layout gives that text zero width and no line boxes.
        /// </summary>
        private static void CorrectInlineParentsInsideInlineBlockFormattingContexts(CssBox box)
        {
            foreach (var child in box.Boxes)
            {
                if (child is CssBoxImage or CssBoxSvg or CssBoxMath) continue;

                if (IsAtomicInlineLevel(child))
                {
                    // Flex/grid item generation and anonymous-table generation own the contents of
                    // their respective formatting contexts. An inline-block is a block container whose mixed
                    // children need CSS 2.1 §9.2.1.1 anonymous block wrappers here, and so is each cell of an
                    // inline-table (a table-cell is a block container too): the walk reaches the cells through the
                    // rows, as it does for a block-level table, where nothing wraps the cell's loose text otherwise.
                    if (child.DerivedStyle.ActualDisplay is Keywords.InlineBlock or Keywords.InlineTable)
                    {
                        CorrectInlineBoxesParent(child);
                    }
                }
                else if (child.IsInline)
                {
                    CorrectInlineParentsInsideInlineBlockFormattingContexts(child);
                }
                else if (child.IsFloated || child.IsAbsolutelyPositioned)
                {
                    // An absolutely positioned child is here for the float's reason (#1299).
                    // Same reasoning as CorrectBlockInsideInlineBlockFormattingContexts' own float arm: a
                    // float joins DomUtils.ContainsInlinesOnly's shallow test (issue #1038), so the box
                    // holding it is routed to THIS specialized walk instead of CorrectInlineBoxesParent's
                    // ordinary per-child recursion - which is the one call that would otherwise reach the
                    // float's own subtree. Without this arm a float's own content (e.g. a floated <div>
                    // holding a mixed inline/block run of its own that needs an anonymous block wrapper)
                    // never got normalized at all.
                    CorrectInlineBoxesParent(child);
                }
            }
        }

        /// <summary>
        /// Joins each contiguous sequence of <b>two or more</b> direct child text runs into one anonymous
        /// block, so the sequence becomes a single flex/grid item
        /// (<see href="https://www.w3.org/TR/css-flexbox-1/#flex-items">css-flexbox-1 §4</see>: "each
        /// contiguous sequence of child text runs is wrapped in an anonymous block container flex item").
        /// Element and generated-content boxes remain items in their own right.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <b>A lone text run is already that anonymous item</b> — the HTML parser gives every text node its
        /// own tagless <see cref="CssBox"/> — so it is deliberately left alone. Wrapping it anyway puts an
        /// auto-sized box between the container and the text, and <i>that</i> box becomes the item: the
        /// measured width is then the wrapper's rather than the text's, and a flex item inheriting
        /// <c>overflow-wrap: anywhere</c> breaks mid-word at the seam. Charts.css's axis labels turned into
        /// "Q"/"1" and "Ma"/"r" on two lines — the same "the wrapper, not the child, became the item" shape
        /// <see cref="CorrectInlineBoxesParent"/>'s own flex/grid guard exists to avoid.
        /// </para>
        /// <para>
        /// So this runs only where a wrapper genuinely changes the item count: adjacent text nodes, which
        /// the parser produces when something that generates no box separates them — a comment, or an
        /// element the tree builder dropped. <c>A&lt;!--x--&gt;B</c> is one text sequence, hence one item.
        /// </para>
        /// </remarks>
        private static void WrapFlexOrGridTextSequences(CssBox box)
        {
            for (var i = 0; i < box.Boxes.Count; i++)
            {
                if (!IsAnonymousTextRun(box.Boxes[i])) continue;

                // A single run is already its own anonymous item - see the remarks above.
                if (i + 1 >= box.Boxes.Count || !IsAnonymousTextRun(box.Boxes[i + 1])) continue;

                var wrapper = CssBox.CreateBlock(box, null, box.Boxes[i++]);
                while (i < box.Boxes.Count && IsAnonymousTextRun(box.Boxes[i]))
                {
                    box.Boxes[i].ParentBox = wrapper;
                }
            }
        }

        private static bool IsAnonymousTextRun(CssBox box) =>
            box.HtmlTag is null && !box.IsPseudoElement && box.Text is not null;

        /// <summary>
        /// Whether <paramref name="box"/> is one of the inline boxes an anonymous block is created to hold.
        /// </summary>
        /// <remarks>
        /// Every inline box is, bar one: an <c>outside</c> <c>::marker</c> (the CSS default) is not part of
        /// its list item's inline flow at all — <c>CssLayoutEngine.FlowBox</c> skips it, and it is positioned
        /// beside the item's principal block box rather than in a line box of it (CSS 2.1 §12.5.1 / CSS Lists
        /// Level 3 §3.1) — so it has no business inside the anonymous block that flow needs. Re-parenting it
        /// there made it a <i>grand</i>child of the item, which the one call that positions a marker
        /// (<c>CssBox.LayoutOutsideMarker</c>) and the one that paints it
        /// (<c>FragmentPainter.FindMarkerFragment</c>) both scan for among <i>direct</i> children: an item
        /// whose content was block-level (<c>&lt;li&gt;&lt;p&gt;…&lt;/p&gt;&lt;/li&gt;</c>) got no marker at
        /// all, on any page (<see href="https://github.com/jhaygood86/PeachPDF/issues/467">#467</see>).
        /// An <c>inside</c> marker <i>is</i> an ordinary flowed inline, and is wrapped like any other.
        /// <para>
        /// A floated box joins the run too, even though <see cref="CssBox.IsBlock"/> reports it as
        /// block-level (CSS 2.1 §9.7 blockifies it): being taken out of the normal flow does not make an
        /// out-of-flow box part of the block-level content around it (CSS Display 3 §2.7's blockification
        /// is a computed-<c>display</c> rule, not a box-generation one), so it must not count as the
        /// "block" half of <see cref="ContainsVariantBoxes"/>'s mixed-content test. Browsers generate no
        /// anonymous-block wrapper around a run merely because a float sits in it; before this, a run
        /// like <c>XY &lt;span style="float:left"&gt;Z&lt;/span&gt; more</c> was split at the float into
        /// two separate anonymous blocks, which ends the line there and places the float as an ordinary
        /// block-level sibling between them instead of beside the text on one shared line
        /// (<see href="https://github.com/jhaygood86/PeachPDF/issues/1038">#1038</see>).
        /// </para>
        /// <para>
        /// An absolutely positioned box joins the run for the same reason: it is out of flow, so it is not the
        /// block-level half of the run's mixed content either. Left out, <c>aaa&lt;span style="position:
        /// absolute"&gt;x&lt;/span&gt;bbb</c> became two anonymous blocks, and <c>bbb</c> started a new line
        /// (<see href="https://github.com/jhaygood86/PeachPDF/issues/1299">#1299</see>).
        /// </para>
        /// </remarks>
        private static bool JoinsTheInlineRun(CssBox box) =>
            (box.IsInline || box.IsFloated || JoinsAsOutOfFlow(box)) && !CssBox.IsOutsideMarker(box);


        private static bool IsInsideTableCell(CssBox box)
        {
            for (var ancestor = box.ParentBox; ancestor is not null; ancestor = ancestor.ParentBox)
            {
                if (ancestor.IsTableCell) return true;
            }

            return false;
        }

        /// <summary>
        /// Whether <paramref name="box"/> clips its content (<c>overflow</c> other than <c>visible</c>) and has a
        /// <c>height</c> or <c>max-height</c> that bounds how much of it shows.
        /// </summary>
        private static bool IsHeightBoundedScrollContainer(CssBox box) =>
            (box.Overflow.Value != Css.Overflow.Visible || box.ClipsWithoutScrolling)
            && (CssValueParser.IsValidLength(box.Height) || CssValueParser.IsValidLength(box.MaxHeight));

        /// <summary>
        /// Whether an absolutely positioned <paramref name="box"/> stays among the inline content around it
        /// (#1299, #2247) rather than standing as a block-level sibling, in a multi-column container too. A
        /// container holding nothing but absolutely positioned children is not wrapped (see
        /// <c>wrapsInlineRunForColumns</c>), so they stay block-level children of the columns engine.
        /// </summary>
        private static bool JoinsAsOutOfFlow(CssBox box) =>
            box.IsAbsolutelyPositioned;

        /// <summary>
        /// Collapses a collapsible white space run that continues across an inline element boundary with
        /// nothing but the boundary itself between the two halves - <a
        /// href="https://www.w3.org/TR/css-text-3/#white-space-phase-1">css-text-3 §4.1.1 phase I</a>: "any
        /// collapsible space immediately following another collapsible space - even one outside the
        /// boundary of the inline containing that space, provided both spaces are within the same inline
        /// formatting context - is collapsed to zero advance width." <c>CssBox.AppendWordsFromText</c>
        /// (via <see cref="CssBox.ParseToWords"/>) only collapses a run WITHIN one text-owning box's own
        /// string; this DOM-normalization-time pass adds the missing "across boxes" half. It runs once
        /// per document, in source order, and only ever removes text a later box already renders nothing
        /// new for - it changes no geometry itself.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Recurses over the whole tree, but only actually walks a sibling list at a box that is itself an
        /// inline formatting context root - a block container (<c>!IsInline</c>) or an <c>inline-block</c>
        /// (the one atomic inline-level box whose own content is ordinary inline flow rather than a
        /// different engine's items). A plain non-atomic inline's (<c>&lt;span&gt;</c>, <c>&lt;b&gt;</c>,
        /// …) children are reached by <see cref="CollapseSiblingRun"/> flattening straight through it from
        /// its own IFC root, not by a separate call rooted at the inline box itself - re-entering there
        /// too would only redo already-settled work (harmless, since a leading run already stripped stays
        /// stripped, but wasted).
        /// </para>
        /// <para>
        /// Deliberately DOM-shape-based, not geometry-based: <see cref="CssLayoutEngine.FlowBox"/>'s own
        /// line-start collapse (css-text-3 phase II) decides a completely different question - whether a
        /// space is the first thing on a laid-out LINE, which depends on where lines happen to wrap - and
        /// runs at layout time, per pass, per fragmentainer. This pass runs once, before any layout, and
        /// only removes a run that is collapsible regardless of where line breaks land, so the two never
        /// fight over the same removal.
        /// </para>
        /// </remarks>
        internal static void CollapseWhitespaceAcrossInlineBoundaries(CssBox box)
        {
            // Inline <svg>/<math> are foreign content: their descendants are read directly by
            // SvgTreeBuilder/MathTreeBuilder and are never laid out as HTML boxes, so HTML box-tree
            // normalization must not descend into (and restructure/retext) them. See CssBoxSvg / issue #159.
            if (box is CssBoxSvg or CssBoxMath) return;

            if ((!box.IsInline || box.DerivedStyle.ActualDisplay == Keywords.InlineBlock) && box.Boxes.Count > 0)
            {
                CollapseSiblingRun(box.Boxes);
            }

            foreach (var childBox in box.Boxes)
            {
                CollapseWhitespaceAcrossInlineBoundaries(childBox);
            }
        }

        /// <summary>
        /// Threads "does a collapsible run already extend into the next sibling" across one inline
        /// formatting context root's own direct children, in source order.
        /// </summary>
        private static void CollapseSiblingRun(List<CssBox> boxes)
        {
            var pending = false;
            foreach (var box in boxes)
            {
                pending = CollapseWhitespaceRun(box, pending);
            }
        }

        /// <summary>
        /// Applies <paramref name="pending"/> - whether a collapsible run is already open coming into
        /// <paramref name="box"/> - and returns whether a (possibly new, possibly the same) collapsible run
        /// is open leaving it, for the next sibling <see cref="CollapseSiblingRun"/> visits.
        /// </summary>
        private static bool CollapseWhitespaceRun(CssBox box, bool pending)
        {
            // display:none generates no box in the rendered flow at all (CorrectTextBoxes' own identical
            // reasoning) - neither a boundary nor content, so whatever was pending before it still is.
            if (box.DerivedStyle.ActualDisplay == Keywords.None) return pending;

            // An outside ::marker sits beside its list item, never inside this flow (see
            // JoinsTheInlineRun's own remarks) - transparent to it either way.
            if (CssBox.IsOutsideMarker(box)) return pending;

            // Out-of-flow content contributes nothing to this containing block's own inline flow
            // (css-text-3 §1.5 ignores it for white space adjacency purposes - the same reasoning
            // CssBox.GetMinMaxSumWords' float branch already leans on for the space before a float).
            if (box.IsFloated || box.Position.Value is PositionMode.Absolute or PositionMode.Fixed)
                return pending;

            // An atomic inline (an image, inline-block, inline-table/-flex/-grid, iframe, math, form
            // field) or a genuinely block-level box is real content standing between the two runs - not
            // "outside the boundary of the inline containing that space" in the phase I sense at all, so
            // it both consumes any pending run and can never itself open a new one.
            //
            // A <br> is the same: it is a forced line break, not an inert inline boundary like a
            // content-less <span> - the white space around it is governed by phase II's line-start
            // removal at layout time (CollapsibleWhitespaceAfterForcedBreak_DoesNotIndentTheLineItOpens),
            // not by this DOM-time pass. Treating it as transparent would let a trailing run BEFORE it
            // merge with a leading run AFTER it straight through the break, which is a different rule
            // than the one this pass implements.
            if (DomUtils.IsAtomicInline(box) || !box.IsInline || box.IsBrElement) return false;

            if (box.Text is not null)
            {
                // A content:'' generated box (kept by CorrectTextBoxes for its border/background) is real
                // in DOM terms but carries zero characters either way - transparent, like display:none.
                if (box.Text.Length == 0) return pending;

                // white-space: pre/pre-wrap text is never collapsible, in either direction: it neither
                // continues a run arriving from an earlier sibling (a pending run is simply dropped, not
                // carried through unaltered content) nor opens one for the next.
                if (box.PreservesSpaces) return false;

                if (pending && StripLeadingCollapsibleWhitespace(box))
                {
                    // The whole run continues unbroken: box's entire (now-removed) text was itself
                    // nothing but the collapsible run merging in - e.g. a chain of several empty/
                    // whitespace-only inlines in a row. The next sibling still has a run open on it.
                    return true;
                }

                return box.Text.Length > 0 && HtmlUtils.IsCollapsibleWhitespace(box.Text[^1]);
            }

            // A plain (non-atomic) inline box with its own children - a <span>/<b>/etc., including a
            // content-less one with no children at all - is transparent: flatten straight through it in
            // document order, the same "outside the boundary of the inline containing that space" case
            // the spec text itself calls out.
            foreach (var childBox in box.Boxes)
            {
                pending = CollapseWhitespaceRun(childBox, pending);
            }

            return pending;
        }

        /// <summary>
        /// Removes <paramref name="box"/>'s leading run of collapsible white space (if it has one) in
        /// place, keeping every per-character array <see cref="CssBidiParagraphResolver.AssignBidiLevels"/>
        /// populated alongside <see cref="CssBox.Text"/> aligned with the shortened string, then re-derives
        /// <see cref="CssBox.Words"/> from it exactly as <see cref="CssBox.ParseToWords"/> always has.
        /// </summary>
        /// <returns>true if the removal consumed the box's entire text (it was nothing but the run).</returns>
        private static bool StripLeadingCollapsibleWhitespace(CssBox box)
        {
            var text = box.Text!;
            var count = 0;
            while (count < text.Length && HtmlUtils.IsCollapsibleWhitespace(text[count]))
                count++;

            if (count == 0) return false;

            box.BidiLevels = box.BidiLevels?[count..];
            box.CharScripts = box.CharScripts?[count..];
            box.JoiningForms = box.JoiningForms?[count..];
            box.UseCategories = box.UseCategories?[count..];
            box.KhmerCategories = box.KhmerCategories?[count..];
            box.Text = text[count..];
            if (box.TextOrigin is { } origin) origin.Offset += count;
            box.LeadingWhitespaceCollapsed = true;
            box.ParseToWords();

            return box.Text.Length == 0;
        }

        private static void CorrectAbsolutelyPositionedInlineElements(CssBox box)
        {
            // An inline <svg>/<math> is a replaced element like an <img>, and takes the same absolute wrapper below; it is only its descendants that
            // the walk must not enter (see the end of this method).
            if (box is { DerivedStyle.ActualDisplay: Keywords.Inline, Position.Value: PositionMode.Absolute })
            {
                var blockBox = new CssBox(box.ParentBox, null);
                blockBox.Display = CssProperty<DisplayMode>.FromValue(Keywords.Block, DisplayMode.Block);
                blockBox.Position = CssProperty<PositionMode>.FromValue(Keywords.Absolute, PositionMode.Absolute);
                blockBox.Left = box.Left;
                blockBox.Top = box.Top;
                blockBox.Bottom = box.Bottom;
                blockBox.Right = box.Right;
                blockBox.Width = box.Width;
                blockBox.Height = box.Height;
                blockBox.TextAlignAll = box.TextAlignAll;

                box.SetGeneratedPosition(CssProperty<PositionMode>.FromValue(Keywords.Static, PositionMode.Static));

                // An absolutely positioned box is blockified (CSS 2.1 section 9.7): the element is not a piece of a line, so its own vertical-align
                // (Tailwind's preflight gives every image `vertical-align: middle`) must not lift it off the top of the wrapper that stands for it.
                if (box is CssBoxImage)
                {
                    box.SetGeneratedDisplay(CssProperty<DisplayMode>.FromValue(Keywords.Block, DisplayMode.Block));
                    box.VerticalAlign = CssProperty<CssKeywordOrValue<VerticalAlignment, LengthOrCalc>>.FromValue(
                        Keywords.Baseline, new CssKeywordOrValue<VerticalAlignment, LengthOrCalc>(VerticalAlignment.Baseline, null));
                }

                box.ParentBox = blockBox;
            }

            // Inline <svg>/<math> are foreign content: their descendants are read directly by
            // SvgTreeBuilder/MathTreeBuilder and are never laid out as HTML boxes, so HTML box-tree
            // normalization must not descend into (and restructure) them. See CssBoxSvg / issue #159.
            if (box is CssBoxSvg or CssBoxMath) return;

            foreach (var childBox in box.Boxes.ToArray())
            {
                CorrectAbsolutelyPositionedInlineElements(childBox);
            }
        }

        /// <summary>
        /// Gives a <c>column-span: all</c> box that is not a direct child of its multi-column container the one position
        /// the columns engine recognizes, by splitting the block boxes between the two around it
        /// (<see href="https://www.w3.org/TR/css-multicol-1/#column-span">css-multicol-1 §3</see>: the content before the spanner
        /// and the content after it each flow in columns of their own). The ancestors become a "before" piece, which keeps the
        /// box's top decoration, and an "after" piece, which keeps its bottom decoration, a slice of the box as
        /// <c>box-decoration-break: slice</c> draws it.
        /// </summary>
        /// <remarks>
        /// Only a spanner reached through plain in-flow block boxes counts: a float, an inline, a table, a flex or grid box,
        /// a list item, a box with a non-visible <c>overflow</c> or another multi-column container between it and its
        /// container makes it a box with no effect, which is what the specification says of a spanner outside the container's
        /// own block flow.
        /// </remarks>
        private static void HoistNestedColumnSpanners(CssBox box)
        {
            if (box.DerivedStyle.ActualDisplay == Keywords.None) return;

            if (box.EstablishesMultiColumnContext && box.ParentBox is not null)
            {
                // Each split moves later siblings into a new piece, so the next spanner is looked for from the top again.
                for (var guard = 0; guard < 10_000 && FindNestedColumnSpanner(box, box) is { } spanner; guard++)
                {
                    SplitAroundColumnSpanner(box, spanner);
                }
            }

            foreach (var child in box.Boxes.ToArray())
            {
                HoistNestedColumnSpanners(child);
            }
        }

        private static CssBox? FindNestedColumnSpanner(CssBox container, CssBox ancestor)
        {
            foreach (var child in ancestor.Boxes)
            {
                if (child.DerivedStyle.ActualDisplay == Keywords.None || child.IsInline || child.IsOutOfFlow) continue;

                if (!ReferenceEquals(ancestor, container) && child.ColumnSpan.Value == ColumnSpanMode.All)
                {
                    return child;
                }

                if (CanBeSplitAroundSpanner(child) && FindNestedColumnSpanner(container, child) is { } found)
                {
                    return found;
                }
            }

            return null;
        }

        private static bool CanBeSplitAroundSpanner(CssBox box) =>
            box.DerivedStyle.ActualDisplay == Keywords.Block
            && !box.EstablishesMultiColumnContext
            && !DomUtils.EstablishesIndependentFormattingContext(box)
            && box is not (CssBoxImage or CssBoxSvg or CssBoxMath);

        private static void SplitAroundColumnSpanner(CssBox container, CssBox spanner)
        {
            var current = spanner;
            CssBox? afterPiece = null;
            CssBox? top = null;

            for (var ancestor = spanner.ParentBox!; ; ancestor = ancestor.ParentBox!)
            {
                var index = ancestor.Boxes.IndexOf(current);
                var followers = ancestor.Boxes.Skip(index + 1).ToList();

                if (followers.Count > 0)
                {
                    var siblings = ancestor.ParentBox!.Boxes;
                    var next = siblings.IndexOf(ancestor) + 1;
                    afterPiece = CssBox.CreateBox(ancestor.ParentBox!, ancestor.HtmlTag, next < siblings.Count ? siblings[next] : null);
                    afterPiece.InheritStyle(ancestor, true);

                    foreach (var follower in followers)
                    {
                        follower.ParentBox = afterPiece;
                    }

                    // A slice: the top edge belongs to the piece before the spanner, the bottom edge to the one after.
                    ancestor.PaddingBottom = "0";
                    ancestor.BorderBottomWidth = "0";
                    ancestor.MarginBottom = ZeroMargin;
                    afterPiece.PaddingTop = "0";
                    afterPiece.BorderTopWidth = "0";
                    afterPiece.MarginTop = ZeroMargin;
                }
                else
                {
                    afterPiece = null;
                }

                if (ReferenceEquals(ancestor.ParentBox, container))
                {
                    top = ancestor;
                    break;
                }

                current = ancestor;
            }

            var afterTop = afterPiece;
            spanner.ParentBox = container;

            // Between the two pieces; at the end when nothing followed the spanner.
            if (afterTop is not null) spanner.SetBeforeBox(afterTop);

            // A piece left holding nothing but its own decoration is dropped, bottom-up.
            for (var piece = top; piece is not null && piece.Boxes.Count == 0 && !ReferenceEquals(piece, container);)
            {
                var parent = piece.ParentBox;
                piece.ParentBox = null;
                piece = parent is not null && !ReferenceEquals(parent, container) ? parent : null;
            }
        }

        private static readonly CssProperty<CssKeywordOrValue<AutoKeyword, LengthOrCalc>> ZeroMargin =
            CssKeywordOrValueParser.FromCssText<AutoKeyword, LengthOrCalc>(
                "0", Map.AutoKeywords, CssValueParser.TryParseLengthOrCalc, AutoKeyword.Auto);

        /// <summary>
        /// Corrects the missing elements in tables per https://www.w3.org/TR/CSS2/tables.html#anonymous-boxes
        /// </summary>
        /// <param name="box"></param>
        private static void CorrectAnonymousTables(CssBox box)
        {
            // Inline <svg>/<math> are foreign content: their descendants are read directly by
            // SvgTreeBuilder/MathTreeBuilder and are never laid out as HTML boxes, so HTML box-tree
            // normalization must not descend into (and restructure) them. See CssBoxSvg / issue #159.
            if (box is CssBoxSvg or CssBoxMath) return;
            // 1. Remove irrelevant boxes
            CorrectAnonymousTablesRemoveIrrelevantBoxes(box);

            foreach (var childBox in box.Boxes.ToArray())
            {
                CorrectAnonymousTablesRemoveIrrelevantBoxes(childBox);
            }


            // 2. Generate missing child wrappers
            CorrectAnonymousTablesGenerateMissingChildWrappers(box);

            foreach (var childBox in box.Boxes.ToArray())
            {
                CorrectAnonymousTablesGenerateMissingChildWrappers(childBox);
            }

            // 3.1 Generate missing table-row parents for every cell first, then 3.2 (missing table/
            // inline-table parents) over a fresh snapshot of the children. Interleaving them per child
            // evaluated rule 3.2 on a misparented cell, never on the anonymous row rule 3.1 wrapped around it,
            // so a following row group's anonymous table collected only later siblings and the row ended up in
            // a separate table (CSS 2.1 §17.2.1: the anonymous row is itself a misparented proper table child
            // that joins the same anonymous table as its consecutive siblings).
            CorrectAnonymousTablesGenerateMissingRowParents(box);

            foreach (var childBox in box.Boxes.ToArray())
            {
                CorrectAnonymousTablesGenerateMissingRowParents(childBox);
            }

            CorrectAnonymousTablesGenerateMissingTableParents(box);

            foreach (var childBox in box.Boxes.ToArray())
            {
                CorrectAnonymousTablesGenerateMissingTableParents(childBox);
            }

            foreach (var childBox in box.Boxes.ToArray())
            {
                CorrectAnonymousTables(childBox);
            }
        }

        private static void CorrectAnonymousTablesRemoveIrrelevantBoxes(CssBox box)
        {
            // 1.1 All child boxes of a 'table-column' parent are treated as if they had 'display: none'
            if (box.DerivedStyle.ActualDisplay is Keywords.TableColumn)
            {
                foreach (var childBox in box.Boxes)
                {
#if DEBUG
                    if (EngineTrace.Enabled) Console.WriteLine($"dom: set child box {childBox.Id} of table-column parent {box.Id} to display: none");
#endif

                    childBox.SetGeneratedDisplay(CssProperty<DisplayMode>.FromValue(Keywords.None, DisplayMode.None));
                }
            }

            // 1.2 If a child C of a 'table-column-group' parent is not a 'table-column' box, then it is treated as if it had 'display: none'.
            if (box.ParentBox?.DerivedStyle.ActualDisplay is Keywords.TableColumnGroup && box.DerivedStyle.ActualDisplay is not Keywords.TableColumn)
            {
#if DEBUG
                if (EngineTrace.Enabled) Console.WriteLine($"dom: set child box {box.Id} to display:none if parent is table-column-group and child is not table-column");
#endif

                box.SetGeneratedDisplay(CssProperty<DisplayMode>.FromValue(Keywords.None, DisplayMode.None));
            }

            // 1.3 This is handled via CorrectTextBoxes above
            // 1.4 This is handled via CorrectTextBoxes above
        }

        /// <summary>
        /// Creates an anonymous table-structure box (CSS 2.1 §17.2.1) under <paramref name="parent"/>. Like any
        /// other box, an anonymous box inherits the inheritable properties of its parent (CSS 2.1 §6.2) -
        /// font, white-space, visibility, direction, border-collapse, empty-cells, ... - rather than keeping the
        /// initial values, which is what a bare <c>new CssBox(parent, null)</c> left behind. Non-inherited
        /// properties (border, margin, padding, background) stay at their initial values.
        /// </summary>
        private static CssBox CreateAnonymousTableBox(CssBox? parent)
        {
            return parent is null ? new CssBox(null, null) : CssBox.CreateBox(parent);
        }

        /// <summary>
        /// CSS 2.1 §17.2.1's "internal table box" (a 'table-cell', 'table-row', row group, 'table-column' or
        /// 'table-column-group' box), extended with 'table-caption' - the two are always listed together in
        /// the whitespace-removal rules (1.3/1.4) and the "proper table child"/"misparented" rules (2.1, 3.2).
        /// </summary>
        private static bool IsInternalTableBoxOrCaption(CssBox box)
        {
            return box.DerivedStyle.ActualDisplay is Keywords.TableCell or Keywords.TableRow or Keywords.TableColumn
                or Keywords.TableColumnGroup or Keywords.TableCaption || box.IsTableRowGroupBox;
        }

        /// <summary>
        /// Whether <paramref name="box"/> can stand next to a whitespace-only anonymous inline box without
        /// that whitespace being removed by CSS 2.1 §17.2.1 rule 1.4 - true for an ordinary inline box (the
        /// pre-existing rule) and, now, for an internal table box or 'table-caption' too, since rule 1.4 only
        /// fires when <em>both</em> immediate siblings are internal-table-box/caption (see the call site).
        /// </summary>
        private static bool IsWhitespaceNeighborKeepWorthy(CssBox box)
        {
            return box.IsInline || IsInternalTableBoxOrCaption(box);
        }

        private static void CorrectAnonymousTablesGenerateMissingChildWrappers(CssBox box)
        {
            // 2.1 If a child C of a 'table' or 'inline-table' box is not a proper table child, then generate an anonymous 'table-row' box around C and all consecutive siblings of C that are not proper table children.
            if (box.ParentBox?.DerivedStyle.ActualDisplay is Keywords.Table or Keywords.InlineTable)
            {
                if (!DomUtils.IsProperTableChild(box))
                {
#if DEBUG
                    if (EngineTrace.Enabled) Console.WriteLine($"dom: if box {box.Id} is not a proper table child and parent is a table, then generate table around element");
#endif

                    var followingMatchingSiblings =
                        DomUtils.GetFollowingSiblings(box, sibling => !DomUtils.IsProperTableChild(sibling), true)
                            .ToList();

                    // SetBeforeBox positions the new wrapper at C's original index in the grandparent
                    // (the constructor above only appends it at the end) - required so the wrapper
                    // takes C's place in document/column order instead of drifting to the end once C
                    // itself is reparented into it below.
                    var tableRowBox = CreateAnonymousTableBox(box.ParentBox);
                    tableRowBox.Display = CssProperty<DisplayMode>.FromValue(Keywords.TableRow, DisplayMode.TableRow);
                    tableRowBox.SetBeforeBox(box);
                    box.ParentBox = tableRowBox;

                    followingMatchingSiblings.ForEach(sib => sib.ParentBox = tableRowBox);
                }
            }

            // 2.2 If a child C of a row group box is not a 'table-row' box, then generate an anonymous 'table-row' box around C and all consecutive siblings of C that are not 'table-row' boxes.
            if (box.ParentBox?.IsTableRowGroupBox ?? false)
            {
                if (box.DerivedStyle.ActualDisplay is not Keywords.TableRow)
                {
#if DEBUG
                    if (EngineTrace.Enabled) Console.WriteLine($"dom: if box {box.Id} is not a table row and parent is a table row group box, then generate table-row around element");
#endif

                    var followingMatchingSiblings =
                        DomUtils.GetFollowingSiblings(box, sibling => sibling.DerivedStyle.ActualDisplay is not Keywords.TableRow, true)
                            .ToList();

                    var tableRowBox = CreateAnonymousTableBox(box.ParentBox);
                    tableRowBox.Display = CssProperty<DisplayMode>.FromValue(Keywords.TableRow, DisplayMode.TableRow);
                    tableRowBox.SetBeforeBox(box);
                    box.ParentBox = tableRowBox;

                    followingMatchingSiblings.ForEach(sib => sib.ParentBox = tableRowBox);
                }
            }

            // 2.3 If a child C of a 'table-row' box is not a 'table-cell', then generate an anonymous 'table-cell' box around C and all consecutive siblings of C that are not 'table-cell' boxes.
            if (box.ParentBox?.DerivedStyle.ActualDisplay is Keywords.TableRow)
            {
                if (box.DerivedStyle.ActualDisplay is not Keywords.TableCell)
                {

#if DEBUG
                    if (EngineTrace.Enabled) Console.WriteLine($"dom: if box {box.Id} is not a table cell and parent is a table row, then generate table-row around element and following  elements");
#endif

                    var followingMatchingSiblings =
                        DomUtils.GetFollowingSiblings(box, sibling => sibling.DerivedStyle.ActualDisplay is not Keywords.TableCell, true)
                            .ToList();

                    var tableCellBox = CreateAnonymousTableBox(box.ParentBox);
                    tableCellBox.Display = CssProperty<DisplayMode>.FromValue(Keywords.TableCell, DisplayMode.TableCell);
                    tableCellBox.SetBeforeBox(box);
                    box.ParentBox = tableCellBox;

                    followingMatchingSiblings.ForEach(sib => sib.ParentBox = tableCellBox);
                }
            }
        }

        private static void CorrectAnonymousTablesGenerateMissingRowParents(CssBox box)
        {
            // 3.1 For each 'table-cell' box C in a sequence of consecutive internal table and 'table-caption' siblings, if C's parent is not a 'table-row' then generate an anonymous 'table-row' box around C and all consecutive siblings of C that are 'table-cell' boxes.
            if (box.DerivedStyle.ActualDisplay is Keywords.TableCell)
            {
                if (box.ParentBox?.DerivedStyle.ActualDisplay is not Keywords.TableRow)
                {
                    var followingMatchingSiblings =
                        DomUtils.GetFollowingSiblings(box, sibling => sibling.DerivedStyle.ActualDisplay is Keywords.TableCell, true)
                            .ToList();

                    var tableRowBox = CreateAnonymousTableBox(box.ParentBox);
                    tableRowBox.Display = CssProperty<DisplayMode>.FromValue(Keywords.TableRow, DisplayMode.TableRow);
                    tableRowBox.SetBeforeBox(box);
                    box.ParentBox = tableRowBox;

                    followingMatchingSiblings.ForEach(sib => sib.ParentBox = tableRowBox);
                }
            }

        }

        private static void CorrectAnonymousTablesGenerateMissingTableParents(CssBox box)
        {
            // 3.2 For each proper table child C in a sequence of consecutive proper table children, if C is misparented then generate an anonymous 'table' or 'inline-table' box T around C and all consecutive siblings of C that are proper table children. (If C's parent is an 'inline' box, then T must be an 'inline-table' box; otherwise it must be a 'table' box.)
            // - A 'table-row' is misparented if its parent is neither a row group box nor a 'table' or 'inline-table' box.
            // - A 'table-column' box is misparented if its parent is neither a 'table-column-group' box nor a 'table' or 'inline-table' box.
            // - A row group box, 'table-column-group' box, or 'table-caption' box is misparented if its parent is neither a 'table' box nor an 'inline-table' box.

            if (DomUtils.IsProperTableChild(box))
            {
                // CSS2.1 §17.2.1 rule 3.2 — whether a proper table child is misparented depends on the
                // child's own type, not merely on whether it has a parent:
                //   - a 'table-row' is misparented unless its parent is a row group box or a table/inline-table;
                //   - a 'table-column' is misparented unless its parent is a table-column-group or a table/inline-table;
                //   - a row group, 'table-column-group', or 'table-caption' is misparented unless its parent is a table/inline-table.
                // (The prior condition AND-ed in "parent is null", which collapsed the whole test to
                // "parent is null" and never wrapped a proper table child under a non-null, non-table
                // parent — so e.g. a `<table style="display:block">`'s rows, or the anonymous row synthesized
                // around cells under a `display:block` `<tr>`, lost their table box and silently dropped all
                // content. That case only became reachable once author `display` could override table tags.)
                var parent = box.ParentBox;
                var parentIsTable = parent?.DerivedStyle.ActualDisplay is Keywords.Table or Keywords.InlineTable;

                var isMisparented = parent is null || box.DerivedStyle.ActualDisplay switch
                {
                    Keywords.TableRow => !parentIsTable && !parent.IsTableRowGroupBox,
                    Keywords.TableColumn => !parentIsTable && parent.DerivedStyle.ActualDisplay is not Keywords.TableColumnGroup,
                    _ => !parentIsTable // row group, table-column-group, or table-caption
                };

                if (isMisparented)
                {
                    var originalParent = box.ParentBox;
                    var isBlockTable = originalParent is null || originalParent.IsBlock;
                    var parentDisplay = isBlockTable ? Keywords.Table : Keywords.InlineTable;
                    var parentDisplayMode = isBlockTable ? DisplayMode.Table : DisplayMode.InlineTable;

                    var followingMatchingSiblings =
                        DomUtils.GetFollowingSiblings(box, DomUtils.IsProperTableChild, true)
                            .ToList();

                    var tableBox = CreateAnonymousTableBox(originalParent);
                    tableBox.Display = CssProperty<DisplayMode>.FromValue(parentDisplay, parentDisplayMode);

                    // Position the synthesized table at the child's original index in the grandparent (the
                    // constructor only appends it) — same as the SetBeforeBox in rules 2.1/2.3/3.1 — so it
                    // takes the child's place in document order instead of drifting to the end once the child
                    // is reparented into it. Skipped only when the child was the root (no parent to order in).
                    if (originalParent is not null)
                    {
                        tableBox.SetBeforeBox(box);
                    }

                    box.ParentBox = tableBox;

                    followingMatchingSiblings.ForEach(sib => sib.ParentBox = tableBox);
                }
            }

        }

        /// <summary>
        /// Check if the given box contains only inline child boxes in all subtree.
        /// </summary>
        /// <param name="box">the box to check</param>
        /// <param name="inspectInlineBlockFormattingContext">whether to inspect <paramref name="box"/>'s
        /// own inline-block formatting context; nested atomic inline descendants remain opaque</param>
        /// <returns>true - only inline child boxes, false - otherwise</returns>
        private static bool ContainsInlinesOnlyDeep(CssBox box, bool inspectInlineBlockFormattingContext = false)
        {
            // An atomic inline-level box is a single opaque item in its parent's inline formatting context:
            // its own contents live in an independent formatting context of their own (CSS Display 3 §2.3),
            // so they are not the parent's block-in-inline problem and must not be inspected here. A
            // replaced element (<img>, inline <svg>) is one - a block-ish child inside the SVG (e.g. a
            // display:none <style>) would otherwise make an ancestor look like it has block-in-inline
            // content and trigger a restructuring split that hoists the SVG's own children out of it (see
            // CssBoxSvg / issue #159) - and so is every inline-level box that runs a layout engine of its
            // own. Descending into one of those hoisted its first block-level child out of the box
            // altogether: an `inline-flex` holding two <div> items kept only the second, drew the first
            // above its own top edge and reported the height of what was left (issue #462).
            if (box is CssBoxImage or CssBoxSvg or CssBoxMath || IsAtomicInlineLevel(box) && !inspectInlineBlockFormattingContext)
            {
                return true;
            }

            foreach (var childBox in box.Boxes)
            {
                // A display:none child renders nothing at all - it is neither the "inline" half nor
                // the "block" half of this box's content, so it must not be able to make an otherwise
                // purely-inline box look like it has a block-in-inline problem (reproduced by an
                // inline-block <select> with a display:none <option> child: without this, the
                // <option> - "not inline" per CssBox.IsInline, since its ActualDisplay is "none", not
                // "inline" - made this method report false for a <select> holding only display:none
                // children, which made the SELECT'S OWN PARENT look like it had block-in-inline
                // content, splitting the parent and hoisting the option out of <select> entirely).
                if (childBox.DerivedStyle.ActualDisplay == Keywords.None)
                    continue;

                // A float establishes a block formatting context of its own (CSS 2.1 §9.4.1) exactly the
                // way an atomic inline-level box does, so whatever it holds is that float's own business,
                // never this ancestor's "block inside inline" problem - matching JoinsTheInlineRun's own
                // shallow treatment of a float as fine either way. Skipped rather than recursed into
                // (unlike the atomic-inline-level early return above, which answers for BOX itself): a
                // float being examined as an ancestor's CHILD here must not be inspected, but the same
                // float reached as this function's own top-level BOX argument (CorrectBlockInsideInline
                // recurses into every child, floats included) still needs its own real content inspected,
                // so a genuine block-inside-inline problem nested inside a float is still corrected.
                if (childBox.IsFloated) continue;

                // An absolutely positioned child is skipped for the same reason: it is out of flow, and
                // CSS 2.1 §9.2.1.1 splits an inline only around an in-flow block-level box. Counting it
                // split its inline ancestor in two and hoisted it out, which moved the content after it
                // onto a new line, took it out of a positioned inline's containing block, and dropped
                // the inline's outline (#1299).
                if (childBox.IsAbsolutelyPositioned) continue;

                if (!childBox.IsInline || !ContainsInlinesOnlyDeep(childBox))
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// Whether the box is an inline-level box that the inline layout path places as one atomic item and
        /// then hands to an engine of its own — <c>inline-flex</c>, <c>inline-grid</c> and
        /// <c>inline-table</c> to their respective layout engines, and <c>inline-block</c> (when its own
        /// content isn't inlines-only) to ordinary block-content layout
        /// (<c>CssLayoutEngine.FlowBox</c>'s atomic-placement branches).
        /// </summary>
        /// <param name="box">the box to check</param>
        /// <returns>true - an atomic inline-level box with a layout path of its own, false - otherwise</returns>
        private static bool IsAtomicInlineLevel(CssBox box) =>
            box.DerivedStyle.ActualDisplay is Keywords.InlineFlex or Keywords.InlineBlock
                or Keywords.InlineTable or Keywords.InlineGrid;

        /// <summary>
        /// Check if the given box contains inline and block child boxes.
        /// </summary>
        /// <param name="box">the box to check</param>
        /// <returns>true - has variant child boxes, false - otherwise</returns>
        /// <remarks>
        /// Asked of the same boxes <see cref="CorrectInlineBoxesParent"/> would wrap, so an
        /// <c>outside</c> <c>::marker</c> does not count as the inline half — see
        /// <see cref="JoinsTheInlineRun"/>. A list item whose every other child is block-level has no
        /// inline run to wrap, and saying otherwise would make this method describe work that method
        /// then declines to do.
        /// </remarks>
        private static bool ContainsVariantBoxes(CssBox box)
        {
            bool hasBlock = false;
            bool hasInline = false;
            for (int i = 0; i < box.Boxes.Count && (!hasBlock || !hasInline); i++)
            {
                // A display:none child is neither half of "variant" content (see the identical
                // reasoning in ContainsInlinesOnlyDeep) - it must not be able to make an otherwise
                // uniformly-inline run of siblings look like it needs a block wrapper.
                if (box.Boxes[i].DerivedStyle.ActualDisplay == Keywords.None)
                    continue;

                // A float counts toward NEITHER half: it joins the run for JoinsTheInlineRun's own
                // purpose (which box the wrapping loop below pulls into an existing run), but a float
                // with nothing genuinely inline anywhere in the box is not itself a reason to wrap
                // anything - CSS 2.1 §9.2.1.1 wraps a block container's inline children away from its
                // block-level ones, and an out-of-flow float, on its own, is neither. Before this read
                // `!box.Boxes[i].IsInline` for hasBlock (true for a float, since floats are blockified)
                // and JoinsTheInlineRun(...) for hasInline (also true for a float, since issue #1038): a
                // LONE floated child then satisfied hasBlock AND hasInline by itself, reporting variance
                // in a box with only one child. CorrectInlineBoxesParent wrapped that lone float into a
                // new anonymous block, whose own lone child was the same float again - infinite regress
                // of ever-deeper single-float wrappers (a real stack overflow: <div><div style=
                // "float:left"></div></div> alone was enough) - and even once that no longer looped, a
                // float immediately after an ordinary block sibling with no other inline content at all
                // (`<div id='before'></div><div style='float:left'></div>`) still got wrapped alone,
                // routing it through FlowBox's inline-formatting-context float placement (positioned
                // from the current line, CSS 2.1 §9.5.1 rule 6) instead of the ordinary block-child path
                // that resolves its margin against the preceding sibling (CssBox.ResolveBlockChildOffset/
                // CollapsedMarginBefore) - dropping the float's own margin-top and clearance handling
                // entirely, since nothing in that box's single-line inline formatting context asks for
                // either.
                // An outside ::marker contributes to NEITHER half either, for a third, separate reason
                // from a float's: it is ordinary inline-level content (CssBox.IsInline is true for it,
                // both "inside" and "outside"), but §12.5.1 positions it beside the item's own principal
                // box rather than in the item's flow at all - JoinsTheInlineRun already excludes it for
                // that reason (see its own remarks). `!JoinsTheInlineRun(...)` alone is therefore NOT the
                // same predicate as "is this genuinely block-level": it is also true of an outside marker,
                // which would otherwise make hasBlock true for an <li> whose only other content is
                // ordinary inline text - a mix ContainsInlinesOnly already reports as inlines-only and
                // CorrectInlineBoxesParent must not wrap. An absolutely positioned box is neither half for
                // a float's reason: it is out of flow (#1299).
                var child = box.Boxes[i];
                var isOutOfFlowOrOutsideMarker = child.IsFloated || JoinsAsOutOfFlow(child) || CssBox.IsOutsideMarker(child);
                var isRealBlock = !child.IsInline && !isOutOfFlowOrOutsideMarker;
                var isRealInline = child.IsInline && !isOutOfFlowOrOutsideMarker;
                hasBlock = hasBlock || isRealBlock;
                hasInline = hasInline || isRealInline;
            }

            return hasBlock && hasInline;
        }

        private static HtmlDocumentMetadata ExtractMetadata(CssBox root)
        {
            string? title = null;
            string? author = null;
            string? subject = null;
            string? keywords = null;
            DateTime? date = null;
            string? generator = null;

            var titleBox = DomUtils.GetBoxByTagName(root, "title");
            if (titleBox != null)
            {
                var raw = string.Concat(titleBox.Boxes.Select(b => b.Text ?? string.Empty)).Trim();
                if (!string.IsNullOrEmpty(raw)) title = raw;
            }

            var metaBoxes = new List<CssBox>();
            CollectBoxesByTagName(root, "meta", metaBoxes);

            foreach (var meta in metaBoxes)
            {
                var name = meta.HtmlTag?.TryGetAttribute("name")?.ToLowerInvariant();
                var content = meta.HtmlTag?.TryGetAttribute("content");
                if (name is null || content is null) continue;

                switch (name)
                {
                    case "author":    author    = content; break;
                    case "subject":   subject   = content; break;
                    case "keywords":  keywords  = content; break;
                    case "generator": generator = content; break;
                    case "date":
                        if (DateTime.TryParse(content, out var dt)) date = dt;
                        break;
                }
            }

            return new HtmlDocumentMetadata(title, author, subject, keywords, date, generator);
        }

        private static void CollectBoxesByTagName(CssBox box, string tagName, List<CssBox> results)
        {
            if (box.HtmlTag?.Name.Equals(tagName, StringComparison.OrdinalIgnoreCase) == true)
                results.Add(box);
            foreach (var child in box.Boxes)
                CollectBoxesByTagName(child, tagName, results);
        }

        #endregion
    }
}
