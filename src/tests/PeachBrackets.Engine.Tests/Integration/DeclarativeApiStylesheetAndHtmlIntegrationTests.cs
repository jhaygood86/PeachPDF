using PeachPDF;
using PeachPDF.Rendering;
using PeachBrackets.Building;
using PeachDrawing.Core;
using PeachDrawing.PDF;
using PeachBrackets.Css;
using PeachBrackets.Html;
using PeachBrackets.Html.Dom;
using PeachBrackets.Html.Parse;
using PeachBrackets.Html.Utils;
using PeachPDF.Layout;
using PeachDrawing.PDF.Engine;
using PeachDrawing.PDF.Engine.Drawing;
using System;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace PeachBrackets.Engine.Tests.Integration
{
    /// <summary>
    /// Layout-assertion tests for the declarative document-building API's newer surface: <c>Class</c>/<c>Id</c>/
    /// <c>Tag</c>/<c>PageName</c>, a document-level <see cref="IDocumentBuilder.Stylesheet"/> (selector matching,
    /// builder-vs-stylesheet precedence, and the <c>@font-face</c>/<c>@property</c>/<c>@page</c> at-rules it can
    /// carry), <see cref="PeachPdfCssContent"/> from <see cref="ReadOnlyMemory{T}"/>, and <c>IContainer.Html(...)</c>
    /// fragment splicing with slot callbacks. Uses the same <see cref="HtmlContainerInt"/>-driven harness as
    /// <c>DeclarativeApiIntegrationTests</c> so assertions land on real post-layout <see cref="CssBox"/> state.
    /// </summary>
    public class DeclarativeApiStylesheetAndHtmlIntegrationTests
    {
        // ─── Class / Id / Tag - inert without a stylesheet ─────────────────────────────────────────────

        [Fact]
        public async Task ClassIdTag_WithNoStylesheetAttached_AreInertMetadataOnly()
        {
            CssBox? box = null;

            await BuildAndLayoutPage(page =>
            {
                page.Content(container =>
                {
                    var cb = (ContainerBuilder)container.Class("card").Id("hero").Tag("li").Padding(20);
                    box = cb.Node.Box;
                });
            });

            Assert.NotNull(box);
            Assert.Equal("card", box!.HtmlTag!.TryGetAttribute("class", ""));
            Assert.Equal("hero", box.HtmlTag.TryGetAttribute("id", ""));
            Assert.Equal("li", box.HtmlTag.Name, ignoreCase: true);
            // No stylesheet was attached, so no selector rule could possibly have applied - the explicit
            // Padding(20) call is the only thing that determined this value.
            Assert.InRange(box.ActualPaddingTop, 19, 21);
        }

        [Fact]
        public async Task Class_CalledTwice_Accumulates_IdCalledTwice_Replaces()
        {
            CssBox? box = null;

            await BuildAndLayoutPage(page =>
            {
                page.Content(container =>
                {
                    var cb = (ContainerBuilder)container.Class("a").Class("b").Id("first").Id("second");
                    box = cb.Node.Box;
                });
            });

            Assert.Equal("a b", box!.HtmlTag!.TryGetAttribute("class", ""));
            Assert.Equal("second", box.HtmlTag.TryGetAttribute("id", ""));
        }

        [Fact]
        public async Task Class_OnThePageContentRoot_WorksDespiteNoDefaultHtmlTag()
        {
            // The page's own content root (PageDescriptorBuilder.Content) is the one declarative box built
            // with a null HtmlTag - EnsureHtmlTag's own lazy-attach path is what this exercises.
            CssBox? rootBox = null;

            await BuildAndLayoutPage(page =>
            {
                page.Content(container =>
                {
                    var cb = (ContainerBuilder)container.Class("page-root");
                    rootBox = cb.Node.Box;
                    cb.Text("x");
                });
            });

            Assert.Equal("page-root", rootBox!.HtmlTag!.TryGetAttribute("class", ""));
        }

        // ─── Stylesheet: selector matching + precedence ────────────────────────────────────────────────

        [Fact]
        public async Task StylesheetClassSelector_AppliesAPropertyTheBuilderNeverTouched()
        {
            var stylesheet = await new PdfGenerator().ParseStyleSheet(".card { border-top-color: rgb(9, 8, 7); border-top-width: 2px; border-top-style: solid; }");
            CssBox? box = null;

            await BuildAndLayoutPage(page =>
            {
                page.Content(container =>
                {
                    var cb = (ContainerBuilder)container.Class("card");
                    box = cb.Node.Box;
                });
            }, stylesheet);

            Assert.Equal(9, box!.ActualBorderTopColor.R);
            Assert.Equal(8, box.ActualBorderTopColor.G);
            Assert.Equal(7, box.ActualBorderTopColor.B);
        }

        [Fact]
        public async Task BuilderSetProperty_WinsOverNonImportantStylesheetRule()
        {
            var stylesheet = await new PdfGenerator().ParseStyleSheet(".card { padding-top: 8px; }");
            CssBox? box = null;

            await BuildAndLayoutPage(page =>
            {
                page.Content(container =>
                {
                    var cb = (ContainerBuilder)container.Class("card").PaddingTop(20);
                    box = cb.Node.Box;
                });
            }, stylesheet);

            // The explicit builder call must win, exactly as an inline style="" would over an author rule.
            Assert.InRange(box!.ActualPaddingTop, 19, 21);
        }

        [Fact]
        public async Task ImportantStylesheetRule_WinsOverBuilderSetProperty()
        {
            var stylesheet = await new PdfGenerator().ParseStyleSheet(".card { padding-top: 8pt !important; }");
            CssBox? box = null;

            await BuildAndLayoutPage(page =>
            {
                page.Content(container =>
                {
                    var cb = (ContainerBuilder)container.Class("card").PaddingTop(20);
                    box = cb.Node.Box;
                });
            }, stylesheet);

            Assert.InRange(box!.ActualPaddingTop, 7, 9);
        }

        // CSS 2.1 §9.7 on the declarative path too, which never runs the HTML cascade: an absolutely positioned box is blockified and its
        // float computed to none (the text beside it was narrowed as beside a float).
        [Theory]
        [InlineData(".abs { position: absolute; float: left; width: 75pt; height: 52.5pt }")]
        [InlineData(".abs { position: absolute; display: inline; float: left; width: 75pt; height: 52.5pt }")]
        [InlineData(".abs { position: fixed; float: right; width: 75pt; height: 52.5pt }")]
        public async Task AbsolutelyPositionedBoxWithFloat_IsNotAFloatOnTheDeclarativePath(string rule)
        {
            var stylesheet = await new PdfGenerator().ParseStyleSheet(".wrap { position: relative; width: 300pt; height: 150pt } " + rule);
            CssBox? abs = null;

            await BuildAndLayoutPage(page =>
            {
                page.Content(container =>
                {
                    var parent = (ContainerBuilder)container.Class("wrap");
                    parent.Column(column =>
                    {
                        abs = ((ContainerBuilder)column.Item().Class("abs")).Node.Box;
                        ((ContainerBuilder)column.Item()).Text("text");
                    });
                });
            }, stylesheet);

            Assert.False(abs!.IsFloated, "float computes to none on an absolutely positioned box");
            Assert.Equal(Keywords.Block, abs.DerivedStyle.ActualDisplay);
        }

        [Fact]
        public async Task DescendantSelector_MatchesAcrossDeclarativelyBuiltAncestorAndChild()
        {
            var stylesheet = await new PdfGenerator().ParseStyleSheet(".parent .child { color: rgb(1, 2, 3); }");
            CssBox? childTextBox = null;

            await BuildAndLayoutPage(page =>
            {
                page.Content(container =>
                {
                    var parent = (ContainerBuilder)container.Class("parent");
                    parent.Column(column =>
                    {
                        var child = (ContainerBuilder)column.Item().Class("child");
                        child.Text("hi");
                        childTextBox = child.Node.Box;
                    });
                });
            }, stylesheet);

            Assert.Equal("rgb(1, 2, 3)", childTextBox!.Color);
        }

        [Fact]
        public async Task Tag_ChangesWhichBareTypeSelectorMatches()
        {
            var stylesheet = await new PdfGenerator().ParseStyleSheet("li { color: rgb(4, 5, 6); }");
            CssBox? taggedBox = null;
            CssBox? untaggedBox = null;

            await BuildAndLayoutPage(page =>
            {
                page.Content(container =>
                {
                    container.Column(column =>
                    {
                        var tagged = (ContainerBuilder)column.Item().Tag("li");
                        tagged.Text("a");
                        taggedBox = tagged.Node.Box;

                        var untagged = (ContainerBuilder)column.Item();
                        untagged.Text("b");
                        untaggedBox = untagged.Node.Box;
                    });
                });
            }, stylesheet);

            Assert.Equal("rgb(4, 5, 6)", taggedBox!.Color);
            Assert.NotEqual("rgb(4, 5, 6)", untaggedBox!.Color);
        }

        [Fact]
        public async Task DocumentStylesheet_ThreadedThroughRealCreateDocumentPipeline_ProducesANonEmptyDocument()
        {
            // Wiring smoke test for the public entry point (IDocumentBuilder.Stylesheet -> DocumentBuilder ->
            // PdfGenerator.AddPages -> AddDeclarativePage), as opposed to the tests above, which call the
            // same underlying DomParser logic directly via the lower-level BuildAndLayoutPage harness.
            var generator = new PdfGenerator();
            var stylesheet = await generator.ParseStyleSheet(".card { background-color: rgb(200, 200, 200); }");

            var document = await generator.CreateDocument(doc =>
            {
                doc.Stylesheet(stylesheet);
                doc.Page(page =>
                {
                    page.Content(container => container.Class("card").Text("Hello"));
                });
            });

            using var ms = new System.IO.MemoryStream();
            document.Save(ms);
            Assert.True(ms.Length > 0);
        }

        [Fact]
        public async Task DocumentStylesheet_AtPageSize_ThroughRealCreateDocumentPipeline_ResizesTheActualPdfPage()
        {
            // Exercises PdfGenerator.AddDeclarativePage's own real "orgPageSize = container.CssPageSize.Value"
            // sync (Track A), not just the test harness's own parallel reimplementation of it - the page
            // builder never calls Size(...), so the stylesheet's base @page rule is what must resize the
            // actual physical PDF page produced by the real pipeline.
            var generator = new PdfGenerator();
            var stylesheet = await generator.ParseStyleSheet("@page { size: 300pt 500pt; }");

            var document = await generator.CreateDocument(doc =>
            {
                doc.Stylesheet(stylesheet);
                doc.Page(page => page.Content(c => c.Text("Hello")));
            });

            Assert.Equal(300, PdfFile.Width(document.Inspect().Pages[0]), 1);
            Assert.Equal(500, PdfFile.Height(document.Inspect().Pages[0]), 1);
        }

        [Fact]
        public async Task DocumentStylesheet_FontFeatureValues_ResolvesThroughTheDeclarativeApi()
        {
            // Regression: HtmlContainerInt.SetDeclarativeRoot (the declarative-API parse path) must build
            // the @font-feature-values registry the same way the HTML-string parse path (DomParser) does
            // - it previously rebuilt FontPaletteValues but not FontFeatureValues, so styleset()/etc.
            // silently resolved to nothing on this path.
            var generator = new PdfGenerator();
            var stylesheet = await generator.ParseStyleSheet(
                "@font-feature-values Arial { @styleset { nice-style: 1; } } " +
                ".alt { font-family: Arial; font-variant-alternates: styleset(nice-style); }");

            CssBox? box = null;
            await BuildAndLayoutPage(page =>
            {
                page.Content(c =>
                {
                    var cb = (ContainerBuilder)c.Class("alt");
                    cb.Text("hello");
                    box = cb.Node.Box;
                });
            }, stylesheet);

            Assert.NotNull(box);
            Assert.Equal([("ss01", 1)], box!.ActualFontVariantAlternates);
        }

        [Fact]
        public async Task PeachPdfCssContent_AddStyleSheetReadOnlyMemory_EmptyMemory_IsANoOp()
        {
            var generator = new PdfGenerator();
            var content = await generator.ParseStyleSheet(".a { color: rgb(1, 1, 1); }");

            await content.AddStyleSheet(ReadOnlyMemory<char>.Empty);

            CssBox? aBox = null;
            await BuildAndLayoutPage(page => page.Content(c =>
            {
                var cb = (ContainerBuilder)c.Class("a");
                cb.Text("a");
                aBox = cb.Node.Box;
            }), content);

            // Still just the original rule - an empty memory added nothing and, more importantly, didn't throw.
            Assert.Equal("rgb(1, 1, 1)", aBox!.Color);
        }

        // ─── @page: Track B merge - branches with only one side present ───────────────────────────────────

        [Fact]
        public async Task AtPageBaseRule_WithNoHeaderFooter_StillMergesItsOwnMarginBoxDeclarations()
        {
            // declarativeBase is null (no Header/Footer) but stylesheetBase is not, AND it declares its own
            // margin box - exercises BuildDeclarativePageRules' "only a stylesheet base" branch's own
            // margin-box copy loop, not just its page-level Style copy.
            var stylesheet = await new PdfGenerator().ParseStyleSheet(
                """@page { margin: 15pt; @top-center { content: "Confidential"; } }""");

            var (_, container) = await BuildAndLayoutPage(page =>
            {
                page.Content(c => c.Text("x"));
            }, stylesheet);

            var margins = PageRuleResolver.SelectApplicableMarginRules(container.PageRules, pageNumber: 1, activeNamedPage: null);
            Assert.Contains(margins, m => m.Selector!.Text!.Contains("top-center", StringComparison.OrdinalIgnoreCase));
            Assert.Equal(15, container.MarginTop, 1);
        }

        [Fact]
        public async Task TwoStylesheetBaseRules_TheEarlierOnesMarginBox_Survives()
        {
            // Issue #2553: BuildDeclarativePageRules took only the stylesheet's last selector-less @page
            // rule, so a later one dropped the footer an earlier one declared.
            var stylesheet = await new PdfGenerator().ParseStyleSheet(
                """
                @page { margin: 15pt; @bottom-center { content: "Footer"; } }
                @page { margin-left: 30pt; @top-center { content: "Header"; } }
                """);

            var (_, container) = await BuildAndLayoutPage(page =>
            {
                page.Content(c => c.Text("x"));
            }, stylesheet);

            var margins = PageRuleResolver.SelectApplicableMarginRules(container.PageRules, pageNumber: 1, activeNamedPage: null);
            Assert.Contains(margins, m => m.Selector!.Text!.Contains("bottom-center", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(margins, m => m.Selector!.Text!.Contains("top-center", StringComparison.OrdinalIgnoreCase));
            Assert.Equal(15, container.MarginTop, 1);
            Assert.Equal(30, container.MarginLeft, 1);
        }

        [Fact]
        public async Task HeaderMarginBoxContent_SurvivesWhenTheStylesheetsOwnPageRulesAreAllNamed_NoBaseRule()
        {
            // declarativeBase is not null (Header used) but stylesheetBase IS null (the stylesheet's only
            // @page rule is named, not a base rule) - exercises BuildDeclarativePageRules' "only a
            // declarative base" branch.
            var stylesheet = await new PdfGenerator().ParseStyleSheet("@page chapter { size: 400pt 600pt; }");

            var (_, container) = await BuildAndLayoutPage(page =>
            {
                page.Header(h => h.Text("HEADER"));
                page.Content(c => c.Text("x"));
            }, stylesheet);

            var margins = PageRuleResolver.SelectApplicableMarginRules(container.PageRules, pageNumber: 1, activeNamedPage: null);
            Assert.Contains(margins, m => m.Selector!.Text!.Contains("top-center", StringComparison.OrdinalIgnoreCase));
        }

        // ─── @property / var() ──────────────────────────────────────────────────────────────────────────

        [Fact]
        public async Task AtProperty_RegisteredInitialValue_ResolvesViaVarWhenNeverSet()
        {
            var stylesheet = await new PdfGenerator().ParseStyleSheet(
                """@property --c { syntax: "<color>"; inherits: false; initial-value: blue; } .box { color: var(--c); }""");
            CssBox? box = null;

            await BuildAndLayoutPage(page =>
            {
                page.Content(container =>
                {
                    var cb = (ContainerBuilder)container.Class("box");
                    box = cb.Node.Box;
                });
            }, stylesheet);

            Assert.Equal("rgb(0, 0, 255)", box!.Color);
        }

        // ─── @font-face (smoke only - see CLAUDE.md's FontFactory-adjacent-test caution) ───────────────

        [Fact]
        public async Task AtFontFace_InDocumentStylesheet_DoesNotThrowAndStillLaysOut()
        {
            var stylesheet = await new PdfGenerator().ParseStyleSheet(
                """@font-face { font-family: "DeclarativeTestFace"; src: local("Arial"); }""");

            var (root, _) = await BuildAndLayoutPage(page =>
            {
                page.Content(container => container.Text("x"));
            }, stylesheet);

            Assert.NotNull(root);
        }

        // ─── @page: Track A (whole-document base geometry) ─────────────────────────────────────────────

        [Fact]
        public async Task AtPageBaseRule_FillsMarginThePageBuilderLeftUnset()
        {
            var stylesheet = await new PdfGenerator().ParseStyleSheet("@page { margin: 50pt; }");

            var (_, container) = await BuildAndLayoutPage(page =>
            {
                page.Content(c => c.Text("x"));
            }, stylesheet);

            Assert.Equal(50, container.MarginTop, 1);
            Assert.Equal(50, container.MarginLeft, 1);
        }

        [Fact]
        public async Task AtPageBaseRule_DoesNotOverrideAnEdgeThePageBuilderSetExplicitly()
        {
            var stylesheet = await new PdfGenerator().ParseStyleSheet("@page { margin: 50pt; }");

            var (_, container) = await BuildAndLayoutPage(page =>
            {
                page.MarginTop(10);
                page.Content(c => c.Text("x"));
            }, stylesheet);

            Assert.Equal(10, container.MarginTop, 1);
            // The other three edges were left unset by the page builder, so the stylesheet still fills them.
            Assert.Equal(50, container.MarginLeft, 1);
        }

        [Fact]
        public async Task AtPageBaseRule_SizeFillsUnsetPageSize()
        {
            var stylesheet = await new PdfGenerator().ParseStyleSheet("@page { size: 300pt 500pt; }");

            var (_, container) = await BuildAndLayoutPage(page =>
            {
                page.Content(c => c.Text("x"));
            }, stylesheet);

            Assert.NotNull(container.CssPageSize);
            Assert.Equal(300, container.CssPageSize!.Value.Width, 1);
            Assert.Equal(500, container.CssPageSize.Value.Height, 1);
        }

        // ─── @page: Track B (header/footer margin-box content survives alongside a stylesheet base rule) ─

        [Fact]
        public async Task AtPageBaseRule_DoesNotSilentlyDropHeaderFooterMarginBoxContent()
        {
            var stylesheet = await new PdfGenerator().ParseStyleSheet("@page { margin: 30pt; }");

            var (_, container) = await BuildAndLayoutPage(page =>
            {
                page.Header(h => h.Text("HEADER"));
                page.Content(c => c.Text("x"));
            }, stylesheet);

            // The merge (DomParser.BuildDeclarativePageRules) must combine the header's own synthesized
            // base rule (its @top-center margin box) with the stylesheet's own base rule (its margin
            // declaration), rather than one silently discarding the other's declarations.
            var margins = PageRuleResolver.SelectApplicableMarginRules(container.PageRules, pageNumber: 1, activeNamedPage: null);
            Assert.Contains(margins, m => m.Selector!.Text!.Contains("top-center", StringComparison.OrdinalIgnoreCase));

            Assert.Equal(30, container.MarginTop, 1);
        }

        // ─── PageName ───────────────────────────────────────────────────────────────────────────────────

        [Fact]
        public async Task PageName_SetsTheCssPagePropertyOnTheBox()
        {
            CssBox? box = null;

            await BuildAndLayoutPage(page =>
            {
                page.Content(container =>
                {
                    var cb = (ContainerBuilder)container.PageName("chapter");
                    box = cb.Node.Box;
                    cb.Text("x");
                });
            });

            Assert.Equal("chapter", box!.PageName);
        }

        [Fact]
        public async Task PageName_CombinedWithNamedAtPageRule_IsSelectableByPageRuleResolver()
        {
            var stylesheet = await new PdfGenerator().ParseStyleSheet("@page chapter { size: 400pt 600pt; }");

            var (_, container) = await BuildAndLayoutPage(page =>
            {
                page.Content(c => c.Text("x"));
            }, stylesheet);

            var rule = PageRuleResolver.SelectPageRule(container.PageRules, pageNumber: 1, activeNamedPage: "chapter");
            Assert.NotNull(rule);
            Assert.Equal("400pt 600pt", rule!.Style.Size);
        }

        // ─── ReadOnlyMemory<char> CSS parsing ──────────────────────────────────────────────────────────

        [Fact]
        public async Task PeachPdfCssContent_FromReadOnlyMemory_MatchesStringOverload()
        {
            const string css = ".x { color: rgb(10, 20, 30); }";
            var generator = new PdfGenerator();

            var fromString = await generator.ParseStyleSheet(css);
            var fromMemory = await generator.ParseStyleSheet(css.AsMemory());

            CssBox? boxFromString = null;
            CssBox? boxFromMemory = null;

            await BuildAndLayoutPage(page => page.Content(c => { var cb = (ContainerBuilder)c.Class("x"); boxFromString = cb.Node.Box; }), fromString);
            await BuildAndLayoutPage(page => page.Content(c => { var cb = (ContainerBuilder)c.Class("x"); boxFromMemory = cb.Node.Box; }), fromMemory);

            Assert.Equal(boxFromString!.ActualColor.R, boxFromMemory!.ActualColor.R);
            Assert.Equal(boxFromString.ActualColor.G, boxFromMemory.ActualColor.G);
            Assert.Equal(boxFromString.ActualColor.B, boxFromMemory.ActualColor.B);
            Assert.Equal(10, boxFromMemory.ActualColor.R);
        }

        [Fact]
        public async Task PeachPdfCssContent_AddStyleSheetReadOnlyMemory_MergesIntoExistingContent()
        {
            var generator = new PdfGenerator();
            var content = await generator.ParseStyleSheet(".a { color: rgb(1, 1, 1); }");
            await content.AddStyleSheet(".b { color: rgb(2, 2, 2); }".AsMemory());

            CssBox? aBox = null;
            CssBox? bBox = null;

            await BuildAndLayoutPage(page => page.Content(c => c.Column(col =>
            {
                var a = (ContainerBuilder)col.Item().Class("a");
                a.Text("a");
                aBox = a.Node.Box;
                var b = (ContainerBuilder)col.Item().Class("b");
                b.Text("b");
                bBox = b.Node.Box;
            })), content);

            Assert.Equal("rgb(1, 1, 1)", aBox!.Color);
            Assert.Equal("rgb(2, 2, 2)", bBox!.Color);
        }

        [Fact]
        public async Task CssData_ParseReadOnlyMemory_ProducesEquivalentDataToStringOverload()
        {
            var renderContext = new HtmlRenderContext { PixelsPerPoint = 1.0 };
            const string css = ".y { color: red; }";

            var fromString = await CssData.Parse(renderContext, css);
            var fromMemory = await CssData.Parse(renderContext, css.AsMemory());

            Assert.Equal(fromString.Stylesheets.Count, fromMemory.Stylesheets.Count);
        }

        // ─── IContainer.Html(...) fragment insertion ───────────────────────────────────────────────────

        [Fact]
        public async Task Html_MultipleTopLevelSiblings_AllBecomeChildrenOfOneWrapper()
        {
            ContainerBuilder? cb = null;

            var (root, _) = await BuildAndLayoutPage(page =>
            {
                page.Content(container =>
                {
                    cb = (ContainerBuilder)container;
                    cb.Html("<div>First</div><span>Second</span>");
                });
            });

            var wrapper = Assert.Single(cb!.Node.Box.Boxes);
            Assert.Equal(DisplayMode.Block, wrapper.Display.Value);
            Assert.Equal(2, wrapper.Boxes.Count);
            Assert.True(LayoutHarnessContains(root, wrapper));
        }

        [Fact]
        public async Task Html_TableFragment_GetsUaDefaultTableDisplayAndAnonymousTableCorrection()
        {
            ContainerBuilder? cb = null;

            await BuildAndLayoutPage(page =>
            {
                page.Content(container =>
                {
                    cb = (ContainerBuilder)container;
                    cb.Html("<table><tr><td>A</td><td>B</td></tr></table>");
                });
            });

            var wrapper = Assert.Single(cb!.Node.Box.Boxes);
            var table = Assert.Single(wrapper.Boxes);
            Assert.Equal(DisplayMode.Table, table.Display.Value);
        }

        [Fact]
        public async Task Html_OwnStyleTag_CascadesAgainstTheFragment()
        {
            ContainerBuilder? cb = null;
            CssBox? divBox = null;

            await BuildAndLayoutPage(page =>
            {
                page.Content(container =>
                {
                    cb = (ContainerBuilder)container;
                    cb.Html("<style>.x { color: rgb(7, 8, 9); }</style><div class=\"x\">hi</div>");
                });
            });

            var wrapper = Assert.Single(cb!.Node.Box.Boxes);
            divBox = wrapper.Boxes.Single(b => b.HtmlTag?.Name.Equals("div", StringComparison.OrdinalIgnoreCase) == true);
            Assert.Equal("rgb(7, 8, 9)", divBox.Color);
        }

        [Fact]
        public async Task Html_WithCallerSuppliedStylesheet_CascadesAgainstIt()
        {
            var stylesheet = await new PdfGenerator().ParseStyleSheet(".y { color: rgb(11, 12, 13); }");
            ContainerBuilder? cb = null;

            await BuildAndLayoutPage(page =>
            {
                page.Content(container =>
                {
                    cb = (ContainerBuilder)container;
                    cb.Html("<div class=\"y\">hi</div>", stylesheet);
                });
            });

            var wrapper = Assert.Single(cb!.Node.Box.Boxes);
            var div = Assert.Single(wrapper.Boxes);
            Assert.Equal("rgb(11, 12, 13)", div.Color);
        }

        [Fact]
        public async Task Html_ADocumentStylesheetRuleDoesNotReachTheFragmentsOwnElements()
        {
            // A document-level stylesheet rule that would otherwise match the fragment's own div must NOT
            // override what the fragment's own (higher-specificity) rule already resolved: the fragment is a
            // shadow tree, which the page's author sheet does not reach into.
            var documentStylesheet = await new PdfGenerator().ParseStyleSheet("div { color: rgb(255, 0, 0); }");
            ContainerBuilder? cb = null;

            await BuildAndLayoutPage(page =>
            {
                page.Content(container =>
                {
                    cb = (ContainerBuilder)container;
                    cb.Html("<style>div { color: rgb(0, 255, 0); }</style><div>hi</div>");
                });
            }, documentStylesheet);

            var wrapper = Assert.Single(cb!.Node.Box.Boxes);
            var div = wrapper.Boxes.Single(b => b.HtmlTag?.Name.Equals("div", StringComparison.OrdinalIgnoreCase) == true);
            Assert.Equal("rgb(0, 255, 0)", div.Color);

            // The wrapper is the page's own div, which the page's rule does reach.
            Assert.Equal("rgb(255, 0, 0)", wrapper.Color);
        }

        [Fact]
        public void Html_Bytes_And_Stream_OverloadsProduceTheSameStructureAsString()
        {
            var renderContext = new HtmlRenderContext { PixelsPerPoint = 1.0 };
            var properties = new DocumentBuildContext(renderContext);
            const string html = "<div>x</div>";

            var byBytes = DocumentBuilder.BuildPage(
                page => page.Content(c => c.Html(System.Text.Encoding.UTF8.GetBytes(html))), properties);
            var byStream = DocumentBuilder.BuildPage(
                page => page.Content(c => c.Html(new System.IO.MemoryStream(System.Text.Encoding.UTF8.GetBytes(html)))), properties);

            // The fragment is the shadow tree of the page's block that hosts it.
            Assert.Equal(html, ShadowOfTheOnlyHost(byBytes).InnerHtml);
            Assert.Equal(html, ShadowOfTheOnlyHost(byStream).InnerHtml);
        }

        private static PeachBrackets.Dom.ShadowRoot ShadowOfTheOnlyHost(PageDescriptorBuilder descriptor)
        {
            var host = Assert.IsAssignableFrom<PeachBrackets.Dom.Element>(Assert.Single(descriptor.Page.Dom.Document.DocumentElement!.ChildNodes));
            return Assert.IsAssignableFrom<PeachBrackets.Dom.ShadowRoot>(host.AttachedShadowRoot);
        }

        [Fact]
        public void Html_IsTerminal_SecondCallThrows()
        {
            var renderContext = new HtmlRenderContext { PixelsPerPoint = 1.0 };
            var properties = new DocumentBuildContext(renderContext);

            DocumentBuilder.BuildPage(page =>
                page.Content(c =>
                {
                    c.Html("<div>first</div>");
                    Assert.Throws<InvalidOperationException>(() => c.Html("<div>second</div>"));
                }), properties);
        }

        // ─── Slot callbacks ─────────────────────────────────────────────────────────────────────────────

        [Fact]
        public async Task Slot_FilledByCallback_ReplacesFallbackContent()
        {
            ContainerBuilder? cb = null;

            await BuildAndLayoutPage(page =>
            {
                page.Content(container =>
                {
                    cb = (ContainerBuilder)container;
                    cb.Html("<div><slot name=\"greeting\">Fallback</slot></div>", onSlot: (slot, slotContainer) =>
                    {
                        Assert.Equal("greeting", slot.Name);
                        Assert.Equal("greeting", slot.Attributes["name"]);
                        slotContainer.Text("Filled!");
                    });
                });
            });

            var wrapper = Assert.Single(cb!.Node.Box.Boxes);
            var div = Assert.Single(wrapper.Boxes);
            var replacement = Assert.Single(div.Boxes);
            var textBox = Assert.Single(replacement.Boxes);
            Assert.Equal("Filled!", textBox.Text);
        }

        [Fact]
        public async Task Html_AShadowTreeInTheFragment_TakesTheHostsChildrenInItsSlots_AndItsSlotIsNotACallbackHole()
        {
            ContainerBuilder? cb = null;
            var asked = 0;

            await BuildAndLayoutPage(page =>
            {
                page.Content(container =>
                {
                    cb = (ContainerBuilder)container;
                    cb.Html(
                        "<div><template shadowrootmode=\"open\"><style>p { margin: 0 }</style><p>shadow <slot></slot></p></template>light</div><slot name=\"hole\">fallback</slot>",
                        onSlot: (slot, _) => { asked++; Assert.Equal("hole", slot.Name); });
                });
            });

            // The shadow tree's slot is not asked about; the document-level slot is.
            Assert.Equal(1, asked);
            var wrapper = Assert.Single(cb!.Node.Box.Boxes);
            var div = wrapper.Boxes.First(b => b.HtmlTag?.Name == "div");
            var paragraph = Assert.Single(div.Boxes, b => b.HtmlTag?.Name == "p");
            Assert.Equal("p", paragraph.HtmlTag!.Name);
            // The slot is display: contents, so the host's text is among the paragraph's own boxes.
            Assert.Contains(paragraph.Boxes, b => b.Text == "light");
        }

        [Fact]
        public async Task Slot_NoCallbackProvided_KeepsFallbackContent()
        {
            ContainerBuilder? cb = null;

            await BuildAndLayoutPage(page =>
            {
                page.Content(container =>
                {
                    cb = (ContainerBuilder)container;
                    cb.Html("<div><slot>Fallback text</slot></div>");
                });
            });

            // The slot is display: contents, so its fallback text is the div's own.
            var wrapper = Assert.Single(cb!.Node.Box.Boxes);
            var div = Assert.Single(wrapper.Boxes);
            Assert.Equal("Fallback text", div.Boxes.Single().Text);
        }

        [Fact]
        public async Task Slot_CallbackDeclinesToAct_KeepsFallbackContent()
        {
            ContainerBuilder? cb = null;
            var callbackInvoked = false;

            await BuildAndLayoutPage(page =>
            {
                page.Content(container =>
                {
                    cb = (ContainerBuilder)container;
                    cb.Html("<div><slot name=\"x\">Fallback text</slot></div>", onSlot: (_, _) =>
                    {
                        callbackInvoked = true;
                        // Deliberately places no content.
                    });
                });
            });

            Assert.True(callbackInvoked);
            var wrapper = Assert.Single(cb!.Node.Box.Boxes);
            var div = Assert.Single(wrapper.Boxes);
            Assert.Equal("Fallback text", div.Boxes.Single().Text);
        }

        [Fact]
        public async Task Slot_MultipleSlots_EachInvokedIndependently()
        {
            ContainerBuilder? cb = null;
            var seenNames = new System.Collections.Generic.List<string>();

            await BuildAndLayoutPage(page =>
            {
                page.Content(container =>
                {
                    cb = (ContainerBuilder)container;
                    cb.Html(
                        "<div><slot name=\"one\">1</slot><slot name=\"two\">2</slot></div>",
                        onSlot: (slot, slotContainer) =>
                        {
                            seenNames.Add(slot.Name);
                            slotContainer.Text($"filled-{slot.Name}");
                        });
                });
            });

            Assert.Equal(new[] { "one", "two" }, seenNames);

            var wrapper = Assert.Single(cb!.Node.Box.Boxes);
            var div = Assert.Single(wrapper.Boxes);
            Assert.Equal(2, div.Boxes.Count);
            Assert.Equal("filled-one", div.Boxes[0].Boxes.Single().Text);
            Assert.Equal("filled-two", div.Boxes[1].Boxes.Single().Text);
        }

        [Fact]
        public async Task Slot_ReplacementContent_ParticipatesNormallyInTheWholeTreeStylesheetPass()
        {
            // Slot-replacement content is built via ordinary ContainerBuilder calls (a child of the fragment's host,
            // in the page's own tree), so it is reachable and stylable by the document-level stylesheet exactly
            // like any other declarative content.
            var stylesheet = await new PdfGenerator().ParseStyleSheet(".filled { color: rgb(20, 30, 40); }");
            ContainerBuilder? cb = null;

            await BuildAndLayoutPage(page =>
            {
                page.Content(container =>
                {
                    cb = (ContainerBuilder)container;
                    cb.Html("<div><slot>fallback</slot></div>", onSlot: (_, slotContainer) =>
                    {
                        var slotBuilder = (ContainerBuilder)slotContainer.Class("filled");
                        slotBuilder.Text("filled");
                    });
                });
            }, stylesheet);

            var wrapper = Assert.Single(cb!.Node.Box.Boxes);
            var div = Assert.Single(wrapper.Boxes);
            var replacement = Assert.Single(div.Boxes);
            Assert.Equal("rgb(20, 30, 40)", replacement.Color);
        }

        [Fact]
        public async Task Slot_NestedInsideAnAncestorSlotsFallback_CallbackNotInvokedOnceTheAncestorIsFilled()
        {
            // Regression: slots are all collected up front, in one pass, before any of them are filled - so
            // a <slot> nested inside an earlier sibling slot's own fallback content is still in that
            // collected list even after the ancestor slot's own fill detaches the whole fallback subtree
            // (including the nested slot) from the live tree. Its callback must NOT fire in that case - the
            // content it would place can never reach the final tree either way, so invoking it would just be
            // a spurious side effect.
            ContainerBuilder? cb = null;
            var invokedNames = new System.Collections.Generic.List<string>();

            await BuildAndLayoutPage(page =>
            {
                page.Content(container =>
                {
                    cb = (ContainerBuilder)container;
                    cb.Html(
                        "<div><slot name=\"outer\"><slot name=\"inner\">inner fallback</slot></slot></div>",
                        onSlot: (slot, slotContainer) =>
                        {
                            invokedNames.Add(slot.Name);
                            if (slot.Name == "outer")
                            {
                                slotContainer.Text("outer filled");
                            }
                        });
                });
            });

            // The inner slot lived only inside the outer slot's own fallback content, which was discarded
            // the moment the outer slot was filled - its callback must never have run.
            Assert.Equal(new[] { "outer" }, invokedNames);

            var wrapper = Assert.Single(cb!.Node.Box.Boxes);
            var div = Assert.Single(wrapper.Boxes);
            var replacement = Assert.Single(div.Boxes);
            Assert.Equal("outer filled", replacement.Boxes.Single().Text);
        }

        // ─── Test harness ───────────────────────────────────────────────────────────────────────────────

        /// <summary>
        /// Builds and lays out exactly one declarative page, mirroring <c>PdfGenerator.AddDeclarativePage</c>
        /// up to (but not including) PDF rendering - including its stylesheet handling (<see cref="HtmlContainer.SetDeclarativeRoot"/>
        /// with a stylesheet, <see cref="DomParser.BuildDeclarativePageRules"/>, <see cref="DomParser.CascadeApplyPageStyles"/>)
        /// - so these tests exercise the same logic <c>AddDeclarativePage</c> (a private method) does,
        /// the same way <c>DeclarativeApiIntegrationTests.BuildAndLayoutPage</c> does for the pre-existing
        /// surface.
        /// </summary>
        private static Task<(CssBox root, HtmlContainerInt container)> BuildAndLayoutPage(
            Action<IPageDescriptor> pageHandler, PeachPdfCssContent? stylesheet = null, PdfGenerateConfig? config = null) =>
            DeclarativeHarness.BuildAndLayoutAsync(pageHandler, stylesheet, config);

        private static bool LayoutHarnessContains(CssBox root, CssBox target)
        {
            if (ReferenceEquals(root, target)) return true;
            foreach (var child in root.Boxes)
            {
                if (LayoutHarnessContains(child, target)) return true;
            }
            return false;
        }
    }
}
