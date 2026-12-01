using System.Text;
using PeachBrackets.Accessibility;

namespace PeachBrackets.Tests;

/// <summary>
/// The ids the accessibility tree gives, pinned for pages of every shape: a host that keeps an id (a screen reader's reference, a test driver) must find an
/// unchanged page with the ids it had, so the way the engine numbers an element can change only if these lines do not.
/// </summary>
public class AccessibilityIdCharacterizationTests
{
    private static void Dump(AccessibilityNode node, int depth, StringBuilder text)
    {
        text.Append(' ', depth * 2).Append(node.Id).Append(' ').Append(node.Role).Append(' ').Append(node.TagName ?? "-").Append('\n');
        foreach (var child in node.Children)
            Dump(child, depth + 1, text);
    }

    private static async Task<string> IdsOfAsync(string html, string head = "")
    {
        var (_, document) = await TestDocument.LoadAsync(TestDocument.Wrap(html, head), new HtmlDocumentOptions { MediaType = MediaType.Screen });
        var text = new StringBuilder();
        Dump(document.GetAccessibilityTree().Root, 0, text);
        return text.ToString();
    }

    [Fact]
    public async Task APageWithScriptStyleCommentsAndNesting()
    {
        var ids = await IdsOfAsync("<h1 id=t>Title</h1><!-- c --><p>one <a href=# id=l>link</a> <b>bold <i>it</i></b></p><script>var a=1;</script><ul><li>a<li>b<ul><li>c</ul></ul><div hidden><span>h</span></div>");
        Assert.Equal(Expected.Nested, ids);
    }

    [Fact]
    public async Task ATableWithImpliedSectionsAndAForm()
    {
        var ids = await IdsOfAsync("<table><tr><th>a<th>b<tr><td>1<td>2</table><form id=f><label for=n>N</label><input id=n><select id=s><option>x<option>y</select><textarea id=ta>t</textarea><button>go</button></form>");
        Assert.Equal(Expected.TableAndForm, ids);
    }

    [Fact]
    public async Task DetailsInlineSvgMathAndGeneratedContent()
    {
        var ids = await IdsOfAsync("<details open id=d><summary>s</summary><p>body</p></details><svg width=20 height=20><g><rect width=5 height=5 /></g></svg><math><mfrac><mi>a</mi><mn>2</mn></mfrac></math><div class=g>g</div>", "<style>.g::before{content:'x'} .none{display:none} .c{display:contents}</style>");
        Assert.Equal(Expected.DetailsSvgMath, ids);
    }

    [Fact]
    public async Task ADeclarativeShadowTreeNumbersItsElementsBeforeTheLightChildren()
    {
        var ids = await IdsOfAsync("<div id=host><template shadowrootmode=open><p id=in>shadow <slot></slot></p></template><span id=light>light</span></div><div class=c><p>after</p></div><div class=none><p>none</p></div>", "<style>.c{display:contents} .none{display:none}</style>");
        Assert.Equal(Expected.Shadow, ids);
    }

    [Fact]
    public async Task AnElementAskedForAfterTheIdsWereKeptKeepsItsId()
    {
        var (_, document) = await TestDocument.LoadAsync(TestDocument.Wrap("<p id=a>a</p><p id=b>b</p><p id=c>c</p>"), new HtmlDocumentOptions { MediaType = MediaType.Screen });
        var first = new StringBuilder();
        Dump(document.GetAccessibilityTree().Root, 0, first);
        var again = new StringBuilder();
        Dump(document.GetAccessibilityTree().Root, 0, again);
        Assert.Equal(first.ToString(), again.ToString());
        Assert.Equal(Expected.Paragraphs, first.ToString());
    }

    private static class Expected
    {
        private static string Lines(params string[] lines) => string.Join((char)10, lines) + (char)10;

        public static readonly string Nested = Lines(
            "root Document -",
            "  e4 Heading h1",
            "  e5 Paragraph p",
            "    e5.t0 Text -",
            "    e6 Link a",
            "    e5.t1 Text -",
            "    e5.t2 Text -",
            "  e10 List ul",
            "    e11 ListItem li",
            "      e11.t0 Text -",
            "    e12 ListItem li",
            "      e12.t0 Text -",
            "      e13 List ul",
            "        e14 ListItem li",
            "          e14.t0 Text -");
        public static readonly string TableAndForm = Lines(
            "root Document -",
            "  e4 Table table",
            "    e5 RowGroup tbody",
            "      e6 Row tr",
            "        e7 ColumnHeader th",
            "        e8 ColumnHeader th",
            "      e9 Row tr",
            "        e10 Cell td",
            "        e11 Cell td",
            "  root.t0 Text -",
            "  e14 TextBox input",
            "  e15 ComboBox select",
            "    e16 Option option",
            "    e17 Option option",
            "  e18 TextBox textarea",
            "  e19 Button button");
        public static readonly string DetailsSvgMath = Lines(
            "root Document -",
            "  e5 Group details",
            "    e6 Button summary",
            "    e7 Paragraph p",
            "      e7.t0 Text -",
            "  e8 GraphicsDocument svg",
            "  e11 Math math",
            "  root.t0 Text -",
            "  root.t1 Text -");
        public static readonly string Shadow = Lines(
            "root Document -",
            "  e6 Paragraph p",
            "    e6.t0 Text -",
            "    e6.t1 Text -",
            "  e10 Paragraph p",
            "    e10.t0 Text -");
        public static readonly string Paragraphs = Lines(
            "root Document -",
            "  e4 Paragraph p",
            "    e4.t0 Text -",
            "  e5 Paragraph p",
            "    e5.t0 Text -",
            "  e6 Paragraph p",
            "    e6.t0 Text -");
    }
}
