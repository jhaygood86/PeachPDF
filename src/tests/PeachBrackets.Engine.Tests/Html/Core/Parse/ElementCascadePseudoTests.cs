using PeachBrackets.Engine.Tests.TestSupport;
using PeachBrackets.Html.Parse;

namespace PeachBrackets.Engine.Tests.Html.Core.Parse
{
    /// <summary>
    /// The pseudo-elements of an element are virtual children whose style the element cascade makes (<see cref="ElementCascade.StyleOfPseudo"/>). Each page is laid out as a document is, and the style the
    /// box cascade gave every pseudo-element box is compared with the style its virtual child computes to: any difference fails the test.
    /// </summary>
    public class ElementCascadePseudoTests
    {
        public static TheoryData<string, string> Pages => new()
        {
            { "generated strings and attr()",
              "<style>p::before { content: 'a ' attr(title) ' b'; color: red; font-weight: bold } p::after { content: ' end'; display: block; margin: 3px } .n::before { content: none } .z::before { content: normal } .u::before { content: url(x.png) }</style>" +
              "<p title=t>text</p><p class=n>none</p><p class=z>normal</p><p class=u>url</p>" },
            { "counters and quotes",
              "<style>body { counter-reset: c } h2::before { counter-increment: c; content: counter(c) '. ' } q::before { content: open-quote } q::after { content: close-quote } q { quotes: '<' '>' }</style>" +
              "<h2>a</h2><h2>b</h2><p>x <q>q <q>inner</q></q></p>" },
            { "list markers",
              "<style>li::marker { color: blue; font-size: 2em } .d { display: list-item; list-style: square inside } .m::marker { content: '* ' } ol { list-style-type: upper-roman }</style>" +
              "<ul><li>a<li class=m>b</ul><ol><li>one<li>two</ol><div class=d>item</div><div style='display:list-item'>plain</div>" },
            { "first-letter and first-line",
              "<style>p::first-letter { font-size: 3em; color: green; float: left } p::first-line { color: red; font-variant: small-caps } div:first-letter { font-weight: bold }</style>" +
              "<p>Paragraph of text that is long enough to wrap onto more lines than one if the width allows it.</p><div><span>Nested</span> text</div>" },
            { "placeholder, selection and highlight",
              "<style>input::placeholder { color: gray; font-style: italic } textarea::placeholder { color: red } p::selection { background: yellow } ::highlight(mark) { color: blue }</style>" +
              "<input placeholder='name'><input placeholder='x' value='filled'><textarea placeholder='area'></textarea><p>selectable</p>" },
            { "combinators, lists and negations",
              "<style>div > p::before { content: '>' } .a .b::after { content: '<' } ul li:first-child::before { content: '1' } :not(.x)::before { color: red } *::after { color: teal } h1, h2::before { content: 'h' } .a + p::before { content: '+' }</style>" +
              "<div class=a><p class=b>p</p></div><p>sib</p><ul><li>a<li>b</ul><h1>t</h1><h2>u</h2><span class=x>x</span>" },
            { "state and structure",
              "<style>a:hover::before { content: 'h' } a:link::after { content: '!'; color: red } p:empty::before { content: 'empty' } li:nth-child(2n)::before { content: 'even' } input:checked + span::before { content: 'checked' }</style>" +
              "<a href=/x>l</a><p></p><ul><li>1<li>2<li>3<li>4</ul><input type=checkbox checked><span>s</span>" },
            { "shadow trees and containers",
              "<style>#c { container-type: inline-size; width: 300px } @container (min-width: 200px) { .q::before { content: 'wide'; color: red } } @container (min-width: 400px) { .q::before { content: 'huge' } } .c::before { content: 'self' }</style>" +
              "<x-card><template shadowrootmode=open><style>:host { display: block } span::after { content: 'inner'; color: green }</style><span part=label>l</span><slot></slot></template><i>a</i></x-card>" +
              "<div id=c><span class=q>q</span></div><div class=c style='container-type: inline-size'>x</div>" },
            { "inheritance through pseudo-elements and variables",
              "<style>:root { --c: #336699; --n: 3 } p { font: bold 14pt/1.5 serif; color: var(--c); text-indent: 1em } p::before { content: 'x'; font-size: 50%; width: calc(var(--n) * 10px); color: inherit; line-height: normal } p::after { content: 'y'; --c: red; color: var(--c); vertical-align: super } .b { position: absolute } .b::before { content: 'abs'; display: inline } .f { display: flex } .f::before { content: 'item' } .t { display: table } .t::after { content: 'cell' }</style>" +
              "<p>t</p><p class=b>b</p><div class=f>f</div><div class=t>t</div>" },
        };

        [Theory]
        [MemberData(nameof(Pages))]
        public async Task EveryPseudoElementComputesToTheStyleItsBoxHas(string name, string body)
        {
            var (root, container) = await LayoutHarness.LayoutAsync(LayoutHarness.Wrap(body));
            var document = LayoutHarness.Descendants(root).First(box => box.HtmlTag?.Node is not null).HtmlTag!.Node!.OwnerDocument!;

            var (differences, compared) = ElementCascade.Verify(container, document);

            Assert.True(differences.Count == 0, name + ": " + string.Join(Environment.NewLine, differences.Take(12)));
            Assert.True(compared >= 4, $"{name}: {compared} were compared");
        }

        public static TheoryData<string, string> BoxlessPages => new()
        {
            { "first-line",
              "<style>p::first-line { color: red; font-weight: bold; vertical-align: super; text-transform: uppercase } .v::first-line { --c: teal; color: var(--c); margin-left: 4pt !important } p:first-line { font-style: italic } div::first-line { letter-spacing: 1pt } b { color: blue } @layer a, b; @layer a { .l::first-line { color: green } } @layer b { .l::first-line { color: orange } }</style>" +
              "<p>First line of a <b>bold</b> and <i>italic <span style='font-size: 2em'>big</span></i> paragraph that wraps well past one line of text in the page.</p><p class=v>variable <em>inner</em></p><div>block <span>span</span></div><p class=l>layered</p><section><p>nested</p></section>" },
            { "selection and highlight",
              "<style>::selection { background: yellow; color: black } p::selection { color: red; text-shadow: 1px 1px blue } em::selection { background: lime } ::highlight(mark) { background: pink } span::highlight(mark) { color: var(--c) } :root { --c: purple } .keep::selection { background: transparent }</style>" +
              "<p>some <em>emphasized <b>bold</b></em> and <span>marked</span> text</p><div class=keep>kept <i>italic</i></div>" },
            { "placeholder",
              "<style>input::placeholder { color: gray; font-style: italic; opacity: .5 } textarea::placeholder { color: red; text-transform: uppercase } #x::placeholder { font-size: 20pt }</style>" +
              "<input placeholder='name'><input id=x placeholder='x'><input placeholder='f' value='v'><textarea placeholder='area'></textarea>" },
        };

        [Theory]
        [MemberData(nameof(BoxlessPages))]
        public async Task TheStylesOfPseudoElementsWithNoBoxAreTheSameWhateverCascadeMadeThem(string name, string body)
        {
            var html = LayoutHarness.Wrap(body);
            PeachBrackets.Html.Parse.DomParser.UseElementCascade.Value = false;
            string onBoxes;
            try
            {
                var (root, _) = await LayoutHarness.LayoutAsync(html);
                onBoxes = BoxStyleCorpusTests.Dump(root);
            }
            finally
            {
                PeachBrackets.Html.Parse.DomParser.UseElementCascade.Value = null;
            }

            PeachBrackets.Html.Parse.DomParser.UseElementCascade.Value = true;
            string onElements;
            try
            {
                var (root, _) = await LayoutHarness.LayoutAsync(html);
                onElements = BoxStyleCorpusTests.Dump(root);

                // The virtual children made the styles.
                var pseudoName = name == "first-line" ? "first-line" : name == "placeholder" ? "placeholder" : "selection";
                Assert.Contains(LayoutHarness.Descendants(root), box => box.HtmlTag?.Node?.PseudoElementNamed(pseudoName) is { Builder: not null });
            }
            finally
            {
                PeachBrackets.Html.Parse.DomParser.UseElementCascade.Value = null;
            }

            Assert.Contains(name == "first-line" ? "::first-line of" : name == "placeholder" ? "::placeholder of" : "::selection of", onBoxes);
            Assert.Equal(onBoxes, onElements);
        }

        [Fact]
        public async Task ThePseudoElementBoxesTakeTheirStyleFromTheirVirtualChildAndTheVirtualChildIsNotInTheTree()
        {
            if (!PeachBrackets.Html.Parse.DomParser.ElementCascadeByDefault)
                return;

            var (root, _) = await LayoutHarness.LayoutAsync(LayoutHarness.Wrap(
                "<style>p::before { content: 'a' } p::after { content: 'b' } p::first-letter { color: red } .d { display: list-item } input::placeholder { color: gray }</style>" +
                "<p id=p>text</p><ul><li id=l>x</ul><div class=d id=d>y</div><input id=i placeholder=ph>"));
            var boxes = LayoutHarness.Descendants(root).ToList();
            var generated = boxes.Where(b => b.IsBeforePseudoElement || b.IsAfterPseudoElement || b.IsMarkerPseudoElement || b.IsFirstLetterPseudoElement).ToList();

            Assert.True(generated.Count >= 5, $"{generated.Count} generated boxes");
            foreach (var box in generated)
            {
                Assert.NotNull(box.PseudoSource);
                Assert.NotNull(box.PseudoSource!.CascadedStyle);
                Assert.Same(box.PseudoSource.Originating, box.IsFirstLetterPseudoElement ? box.FirstLetterOriginatingBox!.HtmlTag!.Node : box.ParentBox!.HtmlTag!.Node);
            }

            var input = boxes.First(b => b.HtmlTag?.TryGetAttribute("id") == "i");
            Assert.NotNull(input.ResolvedPlaceholderStyle?.PseudoSource);

            var paragraph = boxes.First(b => b.HtmlTag?.TryGetAttribute("id") == "p").HtmlTag!.Node!;
            Assert.Single(paragraph.ChildNodes);
            Assert.Empty(paragraph.Children);
            Assert.Empty(paragraph.OwnerDocument!.QuerySelectorAll("p::before, p::after, ::marker"));
            Assert.Contains(paragraph.PseudoElements!, pseudo => pseudo.Name == "before");
        }

        /// <summary>With <c>PEACH_STYLE_CORPUS=&lt;dir&gt;</c> and <c>PEACH_STYLE_PSEUDO=&lt;file&gt;</c>: the same comparison for every showcase, one line a page and the first differences.</summary>
        [Fact]
        public async Task CompareTheCorpus()
        {
            var directory = Environment.GetEnvironmentVariable("PEACH_STYLE_CORPUS");
            var output = Environment.GetEnvironmentVariable("PEACH_STYLE_PSEUDO");
            if (string.IsNullOrEmpty(directory) || string.IsNullOrEmpty(output))
                return;

            var lines = new List<string>();
            foreach (var file in Directory.GetFiles(directory, "*.html").OrderBy(f => f, StringComparer.Ordinal))
            {
                try
                {
                    var (root, container) = await LayoutHarness.LayoutAsync(await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken));
                    var first = LayoutHarness.Descendants(root).FirstOrDefault(box => box.HtmlTag?.Node is not null);
                    if (first is null)
                        continue;

                    var document = first.HtmlTag!.Node!.OwnerDocument!;
                    var pseudo = LayoutHarness.Descendants(root).Count(box => box.IsPseudoElement);
                    var (differences, compared) = ElementCascade.Verify(container, document);
                    lines.Add($"{Path.GetFileName(file)}  {pseudo} pseudo boxes, {compared} compared, {differences.Count} differ");
                    foreach (var difference in differences.Take(4))
                        lines.Add("    " + difference);
                }
                catch (Exception exception)
                {
                    lines.Add(Path.GetFileName(file) + "  error " + exception.GetType().Name + ": " + exception.Message.Split((char)10)[0]);
                }
            }

            await File.WriteAllLinesAsync(output, lines, TestContext.Current.CancellationToken);
        }
    }
}
