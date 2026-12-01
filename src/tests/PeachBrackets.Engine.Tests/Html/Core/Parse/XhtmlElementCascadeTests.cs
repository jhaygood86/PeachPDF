using PeachBrackets.Html;
using PeachBrackets.Html.Dom;
using PeachBrackets.Html.Parse;
using PeachPDF;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using static PeachBrackets.Engine.Tests.TestSupport.LayoutHarness;

namespace PeachBrackets.Engine.Tests.Html.Core.Parse
{
    /// <summary>
    /// An XHTML document's boxes are styled from its elements (the element cascade), and laid out as they are when each box cascades itself: the same geometry, colors, fonts and language,
    /// for each page of a set that covers what the XML parser makes of names, namespaces, entities, text and errors, and for a sample of the XHTML pages of web-platform-tests.
    /// </summary>
    public class XhtmlElementCascadeTests
    {
        private const string Ns = "http://www.w3.org/1999/xhtml";
        private const string Strict =
            "<!DOCTYPE html PUBLIC \"-//W3C//DTD XHTML 1.0 Strict//EN\" \"http://www.w3.org/TR/xhtml1/DTD/xhtml1-strict.dtd\">";

        private static string Page(string body, string head = "", string doctype = "") =>
            $"{doctype}<html xmlns=\"{Ns}\"><head><title>t</title>{head}</head><body style=\"margin:0\">{body}</body></html>";

        private static readonly Dictionary<string, string> Fixtures = new()
        {
            ["plain"] = Page("<h1>Title</h1><p>Some <b>bold</b> text &amp; more.</p><ul><li>one</li><li>two</li></ul><table><tbody><tr><td>c</td></tr></tbody></table>", doctype: "<!DOCTYPE html>"),
            ["nothing-made-up"] = $"<html xmlns=\"{Ns}\"><body><p>a</p></body></html>",
            ["no-table-section"] = Page("<table><tr><td>x</td></tr></table>"),
            ["uppercase-names-in-the-namespace"] = Page("<DIV id=\"a\" CLASS=\"k\">x</DIV><P ID=\"b\">y</P>"),
            ["prefixed-html"] = $"<h:html xmlns:h=\"{Ns}\"><h:body><h:p h:id=\"x\">p</h:p></h:body></h:html>",
            ["empty-elements"] = Page("<div id=\"a\"/><p id=\"b\">x</p><br/><div id=\"c\"></div>"),
            ["cdata-in-style"] = Page("<p>a</p>", head: "<style>/* <![CDATA[ */ p > b { color: red } /* ]]> */</style>"),
            ["text-and-cdata"] = Page("<p>a<![CDATA[b<c]]>d&amp;e</p>"),
            ["comments-and-pis-between-text"] = Page("<p>a<!-- c -->b<?pi x?>c</p><!-- d --><?pi y?>"),
            ["whitespace-everywhere"] = $"<?xml version=\"1.0\"?>\n<html xmlns=\"{Ns}\">\n  <head>\n    <title>t</title>\n  </head>\n  <body>\n    <ul>\n      <li>one</li>\n      <li>two</li>\n    </ul>\n  </body>\n</html>\n",
            ["text-outside-the-root"] = "<!-- c -->\n" + Page("x") + "\n<!-- d -->",
            ["bom"] = "\uFEFF" + Page("<p>x</p>"),
            ["nbsp-strict"] = Page("<p>&nbsp;&copy;&eacute;&mdash;&hellip;&euro;&Alpha;&alpha;&lt;&gt;&amp;&quot;&apos;&#169;&#xA9;</p>", doctype: Strict),
            ["nbsp-html-doctype"] = Page("<p>&nbsp;&copy;</p>", doctype: "<!DOCTYPE html>"),
            ["nbsp-public-only"] = Page("<p>&nbsp;&copy;</p>", doctype: "<!DOCTYPE html PUBLIC \"-//W3C//DTD XHTML 1.0 Transitional//EN\">"),
            ["nbsp-after-prolog"] = Page("<p>&nbsp;&copy;</p>", doctype: "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<!-- c -->\n<!DOCTYPE html>"),
            ["nbsp-legacy-compat"] = Page("<p>&nbsp;</p>", doctype: "<!DOCTYPE html SYSTEM \"about:legacy-compat\">"),
            ["undefined-entity-no-doctype"] = Page("<p>&nbsp;</p>"),
            ["unknown-entity"] = Page("<p>&nosuchentity;</p>", doctype: "<!DOCTYPE html>"),
            ["internal-subset-entity"] = Page("<p>&who;</p>", doctype: "<!DOCTYPE html [ <!ENTITY who \"World\"> ]>"),
            ["external-file"] = Page("<p>x</p>", doctype: "<!DOCTYPE html SYSTEM \"file:///C:/Windows/win.ini\">"),
            ["external-entity"] = Page("<p>x</p>", doctype: "<!DOCTYPE html [ <!ENTITY secret SYSTEM \"file:///C:/Windows/win.ini\"> ]>"),
            ["entity-bomb"] = Page("<p>&h;</p>", doctype: "<!DOCTYPE html [ <!ENTITY a \"aaaaaaaaaa\"> <!ENTITY b \"&a;&a;&a;&a;&a;&a;&a;&a;&a;&a;\"> "
                + "<!ENTITY c \"&b;&b;&b;&b;&b;&b;&b;&b;&b;&b;\"> <!ENTITY d \"&c;&c;&c;&c;&c;&c;&c;&c;&c;&c;\"> "
                + "<!ENTITY e \"&d;&d;&d;&d;&d;&d;&d;&d;&d;&d;\"> <!ENTITY f \"&e;&e;&e;&e;&e;&e;&e;&e;&e;&e;\"> "
                + "<!ENTITY g \"&f;&f;&f;&f;&f;&f;&f;&f;&f;&f;\"> <!ENTITY h \"&g;&g;&g;&g;&g;&g;&g;&g;&g;&g;\"> ]>"),
            ["svg-and-math-in-their-namespaces"] = Page(
                "<svg xmlns=\"http://www.w3.org/2000/svg\" xmlns:xlink=\"http://www.w3.org/1999/xlink\" viewBox=\"0 0 10 10\">"
                + "<clipPath id=\"c\"><rect width=\"1\" height=\"1\"/></clipPath><use xlink:href=\"#c\"/></svg>"
                + "<math xmlns=\"http://www.w3.org/1998/Math/MathML\"><mi>x</mi><mo>+</mo><mn>1</mn></math>"),
            ["svg-prefixed"] = Page("<s:svg xmlns:s=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 1 1\"><s:linearGradient id=\"g\"/><s:rect width=\"1\" height=\"1\"/></s:svg>"),
            ["xlink-with-another-prefix"] = Page("<svg xmlns=\"http://www.w3.org/2000/svg\" xmlns:l=\"http://www.w3.org/1999/xlink\"><use l:href=\"#a\" xlink:href=\"#b\"/></svg>"),
            ["svg-without-namespace"] = Page("<svg width=\"10\" height=\"10\" viewBox=\"0 0 1 1\"><defs><linearGradient id=\"g\"/></defs><clipPath id=\"c\"/><g><rect width=\"1\" height=\"1\"/></g></svg><div id=\"after\"/>"),
            ["math-without-namespace"] = Page("<math><mrow><mi>x</mi><mo>=</mo><mfrac><mn>1</mn><mn>2</mn></mfrac></mrow></math><p>after</p>"),
            ["math-token-holds-html"] = Page("<math><mtext>a <b>bold</b> <I>it</I></mtext><mi>x<mglyph/></mi></math>"),
            ["math-annotation-html"] = Page("<math><semantics><mi>x</mi><annotation-xml encoding=\"text/html\"><DIV>a</DIV></annotation-xml></semantics></math>"),
            ["foreign-object"] = Page("<svg><foreignObject><DIV id=\"x\">y<P>z</P></DIV></foreignObject></svg>"),
            ["foreign-object-with-svg-inside"] = Page("<svg><foreignObject><div><svg viewBox=\"0 0 1 1\"><clipPath id=\"c\"/></svg></div></foreignObject></svg>"),
            ["html-names-inside-svg"] = Page("<svg><div id=\"d\"/><A HREF=\"x\">t</A></svg>"),
            ["html-declared-inside-math"] = Page("<math><mtd><img xmlns=\"http://www.w3.org/1999/xhtml\" src=\"x.png\"/><h:img xmlns:h=\"http://www.w3.org/1999/xhtml\"/></mtd></math>"),
            ["other-namespace-img-input"] = Page("<img xmlns=\"urn:other\" src=\"x.png\"/><x:input xmlns:x=\"urn:other\" type=\"text\"><x:img/></x:input><x:IMG xmlns:x=\"urn:other\"/>"),
            ["other-namespace-svg-math"] = Page("<svg xmlns=\"urn:other\"><rect/></svg><x:math xmlns:x=\"urn:other\"><x:mi>x</x:mi></x:math>"),
            ["html-in-another-namespace-parent"] = Page("<a:b xmlns:a=\"urn:a\"><p>in html ns</p><img xmlns=\"\" src=\"x\"/></a:b>"),
            ["xml-lang-only"] = $"<html xmlns=\"{Ns}\" xml:lang=\"fr\"><body><p lang=\"de\" xml:lang=\"en\">x</p><p xml:lang=\"it\">y</p></body></html>",
            ["lang-and-xml-lang-case"] = $"<html xmlns=\"{Ns}\" xml:lang=\"fr\"><body><p LANG=\"de\" xml:lang=\"en\">x</p></body></html>",
            ["duplicate-attributes-by-case"] = Page("<div ID=\"a\" id=\"b\" Class=\"c\" class=\"d\">x</div>"),
            ["foreign-attribute-case"] = Page("<svg viewBox=\"0 0 1 1\" ViewBox=\"2\"><rect Width=\"1\" width=\"2\"/></svg>"),
            ["xmlns-declarations"] = $"<html xmlns=\"{Ns}\" xmlns:x=\"urn:x\" xmlns:svg=\"http://www.w3.org/2000/svg\"><body x:a=\"1\" data-x=\"2\"><x:y x:z=\"3\"/></body></html>",
            ["no-namespace-html"] = "<html><body><p>x</p></body></html>",
            ["canvas-drawable"] = Page("<canvas content=\"drawable\" width=\"10\" height=\"10\"><p>c</p></canvas><canvas width=\"5\"/>"),
            ["replaced-elements"] = Page("<img src=\"a.png\" alt=\"a\"/><input type=\"text\" value=\"v\"/><select><option>a</option></select><textarea>t</textarea><iframe src=\"x\"/><object data=\"x\"/><video src=\"x\"/><embed src=\"x\"/>"),
            ["template-and-details"] = Page("<template><p>t</p></template><details open=\"\"><summary>s</summary>d</details>"),
            ["script-text"] = Page("<script>if (a &lt; b) { c(); }</script><noscript><p>n</p></noscript>"),
            ["styles"] = Page("<div id=\"a\" class=\"c\" style=\"width:100px\">x</div>", head: "<style><![CDATA[ .c { height: 20px; background-color: rgb(1,2,3) } ]]></style>"),
            ["unclosed"] = $"<html xmlns=\"{Ns}\"><body><p>unclosed</body></html>",
            ["void-without-slash"] = $"<html xmlns=\"{Ns}\"><body><br></body></html>",
            ["unquoted-attribute"] = $"<html xmlns=\"{Ns}\"><body a=b></body></html>",
            ["two-roots"] = $"<html xmlns=\"{Ns}\"><body></body></html><html/>",
            ["lowercase-doctype"] = $"<!doctype html><html xmlns=\"{Ns}\"/>",
            ["empty-source"] = "",
            ["not-xml"] = "not xml",
            ["mismatched-case"] = Page("<p>x</P>"),
            ["error-on-line-three"] = "<html xmlns=\"" + Ns + "\">\n<body>\n<p></b></body></html>",
            ["svg-root"] = "<svg xmlns=\"http://www.w3.org/2000/svg\"/>",
            ["body-root"] = "<body xmlns=\"http://www.w3.org/1999/xhtml\"/>",
            ["deep"] = Page(string.Concat(Enumerable.Repeat("<div>", HtmlParser.MaxElementDepth + 5))),
            ["nested-deep-but-allowed"] = Page(string.Concat(Enumerable.Repeat("<div>", 200)) + "x" + string.Concat(Enumerable.Repeat("</div>", 200))),
            ["pretty-printed"] = $$"""
                <?xml version="1.0"?>
                <!DOCTYPE html PUBLIC "-//W3C//DTD XHTML 1.0 Strict//EN" "http://www.w3.org/TR/xhtml1/DTD/xhtml1-strict.dtd">
                <html xmlns="{{Ns}}">
                  <head>
                    <title>t</title>
                    <style type="text/css">body { margin: 0 } td { border: 1px solid }</style>
                  </head>
                  <body>
                    <h1>Title</h1>
                    <table>
                      <tbody>
                        <tr>
                          <td>a</td>
                          <td>b</td>
                        </tr>
                      </tbody>
                    </table>
                    <p>end</p>
                  </body>
                </html>
                """,
            ["list-table-form"] = Page("<ol><li>a</li><li>b<ul><li>c</li></ul></li></ol><form action=\"x\"><fieldset><legend>l</legend><input type=\"checkbox\" checked=\"checked\"/><button>b</button></fieldset></form><dl><dt>t</dt><dd>d</dd></dl>"),
            ["pseudo-and-counters"] = Page("<h1>a</h1><h1>b</h1><blockquote>q</blockquote>", head: "<style>h1::before { counter-increment: c; content: counter(c) '. ' } blockquote::before { content: open-quote }</style>"),
            ["html-without-head-body"] = $"<html xmlns=\"{Ns}\"><p>x</p><div>y</div></html>",
        };

        // An element in a namespace of its own is styled by its local name once its style comes from the element (a type selector with no namespace matches any namespace, as
        // in a browser), where the box that carries the qualified name (x:input) matched nothing.
        private static readonly HashSet<string> NamespacedNames = ["other-namespace-img-input", "other-namespace-svg-math"];

        public static IEnumerable<object[]> FixtureNames() => Fixtures.Keys.Where(name => !NamespacedNames.Contains(name)).Select(name => new object[] { name });

        // The laid-out tree of the page, its boxes styled from their elements or cascading themselves.
        private static async Task<string> GeometryAsync(string xhtml, bool elementCascade)
        {
            DomParser.UseElementCascade.Value = elementCascade;
            try
            {
                var (root, container) = await LayoutAsync(xhtml, margin: 0, configureContainer: c => c.DocumentSyntax = DocumentSyntax.Xml);
                var sb = new StringBuilder().Append("language=").Append(container.DocumentLanguage).Append('\n');
                Geometry(root, sb, 0);
                return sb.ToString();
            }
            catch (HtmlRenderException error)
            {
                return "error: " + error.Message;
            }
            finally
            {
                DomParser.UseElementCascade.Value = null;
            }
        }

        private static void Geometry(CssBox box, StringBuilder sb, int depth)
        {
            sb.Append(' ', depth).Append(box.GetType().Name).Append(' ').Append(box.HtmlTag?.Name);
            sb.Append(" x=").Append(box.Location.X.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture));
            sb.Append(" y=").Append(box.Location.Y.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture));
            sb.Append(" r=").Append(box.ActualRight.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture));
            sb.Append(" b=").Append(box.ActualBottom.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture));
            sb.Append(" color=").Append(box.Color).Append(" bg=").Append(box.BackgroundColor);
            sb.Append(" font=").Append(box.FontSize).Append(' ').Append(box.Language);
            if (box.Text is not null) sb.Append(" text=\"").Append(box.Text).Append('"');
            sb.Append('\n');
            foreach (var child in box.Boxes)
                Geometry(child, sb, depth + 1);
        }

        [Theory]
        [MemberData(nameof(FixtureNames))]
        public async Task TheElementCascadeStylesAPageAsTheBoxCascadeDoes(string name)
        {
            var xhtml = Fixtures[name];

            // Nothing is loaded from an empty source.
            if (xhtml.Length == 0) return;

            Assert.Equal(await GeometryAsync(xhtml, elementCascade: false), await GeometryAsync(xhtml, elementCascade: true));
        }

        private static string? WptRoot()
        {
            var fromEnvironment = Environment.GetEnvironmentVariable("PEACH_WPT_DIR");
            if (fromEnvironment is not null && Directory.Exists(fromEnvironment)) return fromEnvironment;

            var known = @"C:\Users\jhayg\.peachbrackets-wpt-mathml\wpt\33926aca0f4313541f0ac5d67d4a4ab949d50b16";
            return Directory.Exists(known) ? known : null;
        }

        // Em margins on an element that sets font in the same rule resolve against the element's own font in the element cascade, and against its parent's in the box cascade.
        private static readonly HashSet<string> KnownDifferences = ["bidi-009.xht"];

        // A sample of the .xht and .xhtml files of a web-platform-tests checkout (when there is one on this machine): PEACH_XHTML_STEP=n takes every n-th file (60 by default).
        [Fact]
        public async Task ASampleOfTheWebPlatformTestsXhtmlFilesIsStyledTheSameBothWays()
        {
            if (WptRoot() is not { } root) return;

            var step = int.TryParse(Environment.GetEnvironmentVariable("PEACH_XHTML_STEP"), out var n) && n > 0 ? n : 60;
            var files = Directory.EnumerateFiles(root, "*.*", SearchOption.AllDirectories)
                .Where(f => f.EndsWith(".xht", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".xhtml", StringComparison.OrdinalIgnoreCase))
                .Order(StringComparer.Ordinal)
                .Where((_, index) => index % step == 0)
                .ToList();

            var different = new List<string>();
            foreach (var file in files)
            {
                var xhtml = File.ReadAllText(file);
                if (!string.Equals(await GeometryAsync(xhtml, elementCascade: false), await GeometryAsync(xhtml, elementCascade: true), StringComparison.Ordinal)
                    && !KnownDifferences.Contains(Path.GetFileName(file)))
                {
                    different.Add(Path.GetRelativePath(root, file));
                }
            }

            Assert.True(different.Count == 0, $"{different.Count} of {files.Count} differ, first: {string.Join(", ", different.Take(10))}");
        }
    }
}
