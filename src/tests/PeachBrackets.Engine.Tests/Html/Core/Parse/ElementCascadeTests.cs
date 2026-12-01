using PeachBrackets.Engine.Tests.TestSupport;
using PeachBrackets.Html.Parse;

namespace PeachBrackets.Engine.Tests.Html.Core.Parse
{
    /// <summary>
    /// The cascade run over the elements of the DOM with no box (<see cref="ElementCascade"/>) gives every element the style the box cascade gave it. Each page is laid out as a document is, then the
    /// element cascade is made again from the DOM and compared, element by element, with what the box cascade recorded for the element: any difference fails the test.
    /// </summary>
    public class ElementCascadeTests
    {
        public static TheoryData<string, string> Pages => new()
        {
            { "inheritance, variables and values",
              "<style>:root { --gap: 4pt; --c: #336699 } .a { color: var(--c); margin: var(--gap) 1em; font: bold 14pt/1.5 serif } .b { font-size: 120%; line-height: 2; border: 1px solid currentcolor; background: color-mix(in srgb, currentcolor, white) }</style>" +
              "<div class=a style='padding: 2em'><p class=b>text <span style='font-weight: bolder'>more</span> <em>and</em></p><ul><li>one<li>two</ul></div>" },
            { "legacy attributes",
              "<table border=1 cellpadding=3 align=center><tr><th>h<td bgcolor=#eee align=right width=40>c</table><center><table><tr><td><font size=5 color=red face=serif>big</font></table></center><img src=x.png align=left width=10 height=10><hr align=left size=3><br clear=all><ol type=a><li>x</ol>" },
            { "selectors by structure and state",
              "<style>li:nth-child(2) { color: red } ul:has(.sel) { margin: 3px } .sel + li { color: blue } p:empty { height: 4px } input:checked + span { color: green } a:link { color: teal } :not(.x) > b { color: navy }</style>" +
              "<ul><li>a<li class=sel>b<li>c</ul><p></p><p>t</p><input type=checkbox checked><span>s</span><a href='/x'>l</a><div class=x><b>x</b></div><b>y</b>" },
            { "shadow trees",
              "<style>x-card::part(label) { color: red } x-card { display: block }</style><x-card id=h class=k><template shadowrootmode=open><style>:host { margin: 1px } :host(.k) { padding: 2px } ::slotted(i) { color: green } span { color: blue } </style>" +
              "<span part='label'>l</span><slot></slot></template><i>a</i><b>b</b></x-card>" },
            { "container queries",
              "<style>#c { container-type: inline-size; width: 300px } @container (min-width: 200px) { .q { color: red } } @container (min-width: 400px) { .q { color: blue } } @container style(--theme: dark) { .s { color: teal } }</style>" +
              "<div id=c style='--theme: dark'><span class=q>q</span><i class=s>s</i></div>" },
            { "pseudo-elements and generated content",
              "<style>p::before { content: 'a' } .x::after { content: 'b' } li::marker { color: red } p:first-line { color: green } p::first-letter { font-size: 2em }</style><p class=x>para</p><ul><li>l</ul>" },
            { "auto directionality",
              "<p dir=auto>אב text</p><p dir=auto>latin א</p><bdi>אב</bdi><bdi dir=bogus>abc</bdi><div dir=auto><span dir=ltr>x</span><b>א</b></div><p dir=rtl>r</p>" },
            { "a frame in a link",
              "<a href='/x'><iframe src='about:blank' width=40 height=20></iframe></a><iframe width=40 height=20></iframe>" },
            { "quirks mode",
              "<div style='margin: 1em'><table><tr><td>cell</td></tr></table><p>p</p><h1>h</h1></div>" },
        };

        [Theory]
        [MemberData(nameof(Pages))]
        public async Task TheElementCascadeGivesEveryElementTheStyleTheBoxCascadeDid(string name, string body)
        {
            var html = name == "quirks mode" ? body : LayoutHarness.Wrap(body);
            var (root, container) = await LayoutHarness.LayoutAsync(html);
            var document = LayoutHarness.Descendants(root).First(box => box.HtmlTag?.Node is not null).HtmlTag!.Node!.OwnerDocument!;

            var (differences, compared) = ElementCascade.Verify(container, document);

            Assert.True(differences.Count == 0, name + ": " + string.Join(Environment.NewLine, differences.Take(12)));
            Assert.True(compared >= 4, $"{name}: {compared} elements were compared");
        }
        /// <summary>
        /// With <c>PEACH_STYLE_CORPUS=&lt;dir&gt;</c> (the HTML the harness's <c>--html-only</c> exports) and <c>PEACH_STYLE_ELEMENTS=&lt;file&gt;</c>: makes the element cascade of every page again and writes, per page, how many
        /// elements it compared and the first differences it found.
        /// </summary>
        [Fact]
        public async Task CompareTheCorpus()
        {
            var directory = Environment.GetEnvironmentVariable("PEACH_STYLE_CORPUS");
            var output = Environment.GetEnvironmentVariable("PEACH_STYLE_ELEMENTS");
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
                    {
                        lines.Add(Path.GetFileName(file) + "	no elements");
                        continue;
                    }

                    var (differences, compared) = ElementCascade.Verify(container, first.HtmlTag!.Node!.OwnerDocument!);
                    lines.Add($"{Path.GetFileName(file)}	{compared} compared, {differences.Count} differ");
                    foreach (var difference in differences.Take(3))
                        lines.Add("    " + difference);
                }
                catch (Exception exception)
                {
                    lines.Add(Path.GetFileName(file) + "	error " + exception.GetType().Name + ": " + exception.Message.Split((char)10)[0]);
                }
            }

            await File.WriteAllLinesAsync(output, lines, TestContext.Current.CancellationToken);
        }
        [Fact]
        public async Task ADocumentWhoseBoxesWereEditedWithoutItsDom_IsNoLongerStyledFromTheDom()
        {
            var (root, container) = await LayoutHarness.LayoutAsync(LayoutHarness.Wrap("<p id=a>one</p><p id=b>two</p>"));
            var box = LayoutHarness.Descendants(root).First(b => b.HtmlTag?.TryGetAttribute("id") == "a");
            var cascade = new ElementCascade(container, container.CssData!, container.PreviousPassContainerSizes);

            Assert.True(cascade.CanStyle(box));

            container.BoxTreeEdited = true;

            Assert.False(cascade.CanStyle(box));
        }
    }
}
