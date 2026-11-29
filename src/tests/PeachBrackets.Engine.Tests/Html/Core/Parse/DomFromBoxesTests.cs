using PeachBrackets.Dom;
using PeachBrackets.Html.Dom;
using PeachBrackets.Html.Parse;
using PeachBrackets.ScriptHosting;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace PeachBrackets.Engine.Tests.Html.Core.Parse
{
    /// <summary>
    /// The DOM the parser's boxes are read as (<see cref="DomFromBoxes"/>) says what those boxes say: a document written back as HTML from the DOM is
    /// the document written back from the boxes, for markup that exercises every part of the tree construction (tables and foster parenting, formatting
    /// elements and the adoption agency, foreign content, templates, declarative shadow roots, quirks).
    /// </summary>
    public class DomFromBoxesTests
    {
        public static TheoryData<string> Corpus() =>
        [
            "<!DOCTYPE html><html><head><title>t</title></head><body><p>Hello <b>bold <i>both</b> italic</i> after</p></body></html>",
            "<p>One<p>Two<div>Three</div><p>Four",
            "<table><tr><td>a<td>b<tr><td>c</table>",
            "<table><div>fostered</div><tr><td>cell</td></tr>text between</table>",
            "<ul><li>one<li>two<ul><li>nested</ul><li>three</ul>",
            "<a href=1>x<a href=2>y</a>z</a>",
            "<b><p>formatting across a block</b> still bold?</p>",
            "<pre>\n\nleading</pre><textarea>\nrow</textarea><listing>\nx</listing>",
            "<svg viewBox='0 0 10 10' xlink:href='#a'><circle r=1 /><foreignObject><div>html inside</div></foreignObject><title>t</title></svg>",
            "<math><mi>x</mi><mo>+</mo><mn>1</mn><mtext><b>html</b></mtext><annotation-xml encoding='text/html'><p>h</p></annotation-xml></math>",
            "<p>a &amp; b &lt; c &nbsp; d &quot;e&quot;</p>",
            "<div title=\"a &quot;q&quot; &amp; b\" data-x='1' DATA-Y=2>attrs</div>",
            "<select><option>a<optgroup label=g><option>b</select>",
            "<form><input name=a><button>b</button></form><input type=checkbox checked>",
            "<template><p>in template</p><template><i>nested</i></template></template><div>after</div>",
            "<div id=host><template shadowrootmode=open shadowrootdelegatesfocus shadowrootclonable shadowrootserializable><slot></slot><p>shadow</p></template><span>light</span></div>",
            "<my-widget><template shadowrootmode=closed><b>x</b></template>y</my-widget>",
            "<span><template shadowrootmode=open>no host for template inside span? span is a host</template></span>",
            "<input><template shadowrootmode=open>not a host</template>",
            "<script>if (a < b && c > d) { x = '</p>'; }</script><style>p > b { color: red }</style><noscript><p>ns</p></noscript>",
            "<frameset><frame src=a></frameset>",
            "text only, no tags",
            "<html lang=en dir=rtl><body class=a id=b onload='x()'>body</body></html>",
            "<p>café 中文 😀</p>",
            "<br><hr><img src=a.png alt=''><wbr><embed src=x>",
            "<dl><dt>t<dd>d<dt>t2<dd>d2</dl>",
            "<h1>a<h2>b</h2></h1><p>c",
            "<object data=x><param name=a value=b>fallback</object>",
            "<details open><summary>s</summary>body</details>",
            "<ruby>base<rt>rt</rt><rp>(</rp></ruby>",
            "<div><p>unclosed<span>deep<b>deeper<i>deepest",
        ];

        private static string BoxesToHtml(string source)
        {
            var mathAsBoxes = HtmlParser.ParseMathAsBoxes.Value;
            var keepText = HtmlParser.KeepMathTokenText.Value;
            HtmlParser.ParseMathAsBoxes.Value = true;
            HtmlParser.KeepMathTokenText.Value = true;
            try
            {
                using var root = HtmlParser.ParseDocument(source, out _, root: null, document: true);
                var roots = new HashSet<CssBox>();
                Collect(root, roots);
                return ScriptSerializer.SerializeChildren(root, new ShadowSerialization(Serializable: true, roots));
            }
            finally
            {
                HtmlParser.ParseMathAsBoxes.Value = mathAsBoxes;
                HtmlParser.KeepMathTokenText.Value = keepText;
            }

            static void Collect(CssBox box, HashSet<CssBox> roots)
            {
                if (box.ShadowRoot is { } shadow)
                {
                    roots.Add(shadow.Root);
                    Collect(shadow.Root, roots);
                }

                foreach (var child in box.Boxes)
                {
                    Collect(child, roots);
                }
            }
        }

        private static string DomToHtml(string source)
        {
            var document = HtmlParser.ParseToDom(source);
            return string.Concat(document.ChildNodes.Where(n => n is not DocumentType).Select(n => HtmlSerializer.SerializeNode(n, shadowRoots: true)));
        }

        [Theory]
        [MemberData(nameof(Corpus))]
        public void TheDomWritesBackAsTheBoxesDo(string source)
        {
            var fromBoxes = BoxesToHtml(source);

            Assert.NotEmpty(fromBoxes);
            Assert.Equal(fromBoxes, DomToHtml(source));
        }

        [Fact]
        public void TheDocumentTypeAndModeComeFromTheDoctype()
        {
            var document = HtmlParser.ParseToDom("<!DOCTYPE html PUBLIC \"-//W3C//DTD HTML 4.01//EN\" \"http://www.w3.org/TR/html4/strict.dtd\"><p>x");
            var type = Assert.IsType<DocumentType>(document.FirstChild);

            Assert.Equal("html", type.Name);
            Assert.Equal("-//W3C//DTD HTML 4.01//EN", type.PublicId);
            Assert.Equal("http://www.w3.org/TR/html4/strict.dtd", type.SystemId);
            Assert.Same(type, document.Doctype);
            Assert.Equal("html", document.DocumentElement!.LocalName);
            Assert.NotNull(document.Body);
            Assert.NotNull(document.Head);

            Assert.Equal(DocumentMode.Quirks, HtmlParser.ParseToDom("<p>no doctype").Mode);
            Assert.Equal(DocumentMode.NoQuirks, HtmlParser.ParseToDom("<!DOCTYPE html><p>x").Mode);
            Assert.Null(HtmlParser.ParseToDom("<p>no doctype").Doctype);
        }

        [Fact]
        public void ElementsCarryTheirNamespacesAndAdjustedAttributes()
        {
            var document = HtmlParser.ParseToDom("<!DOCTYPE html><svg xlink:href='#a' xml:lang=en><foreignObject><p id=p>h</p></foreignObject></svg><math><mi>x</mi></math>");
            var svg = document.GetElementsByTagName("svg").Single();
            var foreign = document.GetElementsByTagName("foreignObject").Single();

            Assert.Equal(Namespaces.Svg, svg.NamespaceURI);
            Assert.Equal("#a", svg.GetAttributeNS(Namespaces.XLink, "href"));
            Assert.Equal("en", svg.GetAttributeNS(Namespaces.Xml, "lang"));
            Assert.Equal(Namespaces.Svg, foreign.NamespaceURI);
            Assert.Equal(Namespaces.Html, document.GetElementById("p")!.NamespaceURI);
            Assert.Equal(Namespaces.MathMl, document.GetElementsByTagName("math").Single().NamespaceURI);
            Assert.Equal(Namespaces.MathMl, document.GetElementsByTagName("mi").Single().NamespaceURI);
            Assert.Equal("x", document.GetElementsByTagName("mi").Single().TextContent);
        }

        [Fact]
        public void ATemplatesChildrenAreItsContentAndADeclarativeRootIsAShadowRoot()
        {
            var document = HtmlParser.ParseToDom("<template id=t><p>in</p></template><div id=h><template shadowrootmode=open><b>s</b></template><i>light</i></div>");
            var template = document.GetElementById("t")!;
            var host = document.GetElementById("h")!;

            Assert.Empty(template.ChildNodes);
            Assert.Equal("p", Assert.IsType<Element>(template.Content!.FirstChild).LocalName);
            Assert.NotNull(host.ShadowRoot);
            Assert.Equal("b", host.ShadowRoot!.FirstChild is Element shadowChild ? shadowChild.LocalName : null);
            Assert.Equal(["i"], host.Children.Select(c => c.LocalName));
        }

        [Fact]
        public void AdjacentTextIsOneTextNode()
        {
            var document = HtmlParser.ParseToDom("<p>a&amp;b<!-- gone -->c</p>");
            var paragraph = document.GetElementsByTagName("p").Single();

            Assert.Equal("a&bc", Assert.IsAssignableFrom<PeachBrackets.Dom.Text>(Assert.Single(paragraph.ChildNodes)).Data);
        }

        // PEACH_DOM_CORPUS=<dir of .html files>: every file is read both ways, the way the showcase documents are checked before a parser change.
        [Fact]
        public void EveryFileOfTheCorpusDirectoryWritesBackAsTheBoxesDo()
        {
            var directory = Environment.GetEnvironmentVariable("PEACH_DOM_CORPUS");
            if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
            {
                return;
            }

            var failures = new List<string>();
            foreach (var file in Directory.EnumerateFiles(directory, "*.html").OrderBy(f => f, StringComparer.Ordinal))
            {
                var source = File.ReadAllText(file);
                if (BoxesToHtml(source) != DomToHtml(source))
                {
                    failures.Add(Path.GetFileName(file));
                }
            }

            Assert.True(failures.Count == 0, string.Join(", ", failures));
        }
    }
}
