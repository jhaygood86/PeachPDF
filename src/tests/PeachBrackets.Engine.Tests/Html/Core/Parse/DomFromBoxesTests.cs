using PeachBrackets.Dom;
using PeachBrackets.Html.Dom;
using PeachBrackets.Html.Parse;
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

        public static TheoryData<string> ErrorRecoveryCorpus() =>
        [
            "<table><caption>c<p>x</caption><tr><td>a</table>",
            "<table><caption>c<table><tr><td>x</table></caption></table>",
            "<table><colgroup><col><col></colgroup><tr><td>1</table>",
            "<table><colgroup>text<col></colgroup></table>",
            "<table><col><tr><td>1</table>",
            "<table><tbody><td>x</td></tbody></table>",
            "<table><tr><td>a<tr><td>b</table>",
            "<table><tr><caption>c</table>",
            "<table><tr><tbody><tr><td>q</table>",
            "<table><thead><tr><td>x<tfoot><tr><td>y<tbody><tr><td>z</table>",
            "<table><input type=hidden><input type=text></table>",
            "<table><form><input></form></table>",
            "<table><style>p{}</style><script>1</script><template><td>x</template></table>",
            "<table><td>x<table><td>y</table>",
            "<table>text<tr><td>a</td></tr> more</table>",
            "<table> <tr> <td>a</td> </tr> </table>",
            "<table><tr><td><select><option>a<tr><td>b</table>",
            "<table><tr><td><select><option>a<caption>b</select></table>",
            "<select><option>a<optgroup><option>b<hr></select>",
            "<select><select>x</select>",
            "<select><input><textarea>t</textarea>y</select>",
            "<select><table><tr><td>z</table></select>",
            "<table><tr></table>x",
            "<table><tr><td>x</tr></td></table>",
            "<table></td></tr></tbody></caption></colgroup></table>",
            "<table><tr><td></table>stuff",
            "<table><thead></tbody><tfoot></thead></table>",
            "<table><colgroup></colgroup></colgroup></table>",
            "<table></colgroup><tr><td>1</table>",
            "<table><tr><td><p>x</table>",
            "<table>x</table>",
            "<table><tr>x</tr></table>",
            "<table>a b<td>c</table>",
            "<table></p></table>",
            "<table><div>a</div></table>",
            "<table></b></table>",
            "<table><caption></caption></caption><colgroup>",
            "<table><tr><th>a</th><td>b</table></body></html>",
            "<table><tr><td>a</td><th>b</th></tr><tr><th>c</th></tr></table>",
            "<table><tfoot><tr><td>1</table><table><tbody><tr><td>2</table>",
            "<button><button>x</button></button>",
            "<button><p>x</button>",
            "<a>1<table><a>2</table>",
            "<nobr>1<nobr>2</nobr>",
            "<a><nobr><a>x</a></nobr></a>",
            "<a href=1>a<div>b<a href=2>c</a></div></a>",
            "<template><tr><td>1</template>",
            "<template><col></template>",
            "<template><tbody><tr><td>2</template>",
            "<template><td>3</template>",
            "<template><caption>4</template>",
            "<template><template></template></template>",
            "<template><div></template>",
            "<image src=a><img src=b>",
            "<html><head></head><head><title>a</title></head><body>b</body></html>c",
            "<html><body></body></html><p>x",
            "</p><p>stray end",
            "</br>text",
            "<!DOCTYPE html></head>x",
            "<html><head><title>t</head><p>y",
            "<head></head>after",
            "<body><body class=a><p>x",
            "<html a=1><html b=2><body>x",
            "<p>one<p>two",
            "<b><i><p>x</b>y</i>z",
            "<a><div><a>x</a></div></a>",
            "<b><div>x</b>y</div>",
            "<b>1<p>2<b>3</p>4",
            "<b><b><b><b><b><div><b><b>x</div></b>",
            "<a><b><div><i>x</a>y",
            "<b><i><div>1</b>2</i>3",
            "<b><b><b><b>x",
            "<p>1<b>2<i>3</p>4</b>5</i>",
            "<font color=red><div>a</font>b</div>",
            "<em><div><span>x</em>y</span></div>",
            "<b><table><tr><td>x</b>y</table>",
            "<i><p><b>x</i>y</b>",
            "<div><b><span>x</div>y</b>",
            "<u>1<div>2<u>3</div>4</u>",
            "<ul><li>a<li>b<ul><li>c</ul></ul>",
            "<dl><dt>a<dd>b<dt>c</dl>",
            "<h1><h2>x</h2></h1>",
            "<p><h1>a</h1>",
            "<li><p>x</li><li>y",
            "<p><table><tr><td>x</table>",
            "<p>a<hr>b",
            "<center><p>x</center>",
            "<form><form><input></form></form>",
            "<math><mi>x<svg><desc>d</desc></svg></mi></math>",
            "<svg><foreignObject><p>x<b>y</foreignObject>z",
            "<svg><p>x</svg>",
            "<svg><title><b>x</b></title></svg>",
            "<math><annotation-xml encoding=\"text/html\"><p>a</p></annotation-xml><mtext><b>x</b></mtext></math>",
            "<svg><circle></circle><br></svg>",
            "<noscript><p>x</noscript>",
            "<head><noscript><p>x</noscript></head>",
            "<title>a<b>b</title><textarea><b>c</textarea>",
            "<style>a{}</style><script>var a;</script><plaintext>x<b>",
            "<body><frameset></frameset>",
            "<frameset><noframes>x</noframes></frameset>",
            "<xmp><b>x</xmp><iframe><b>y</iframe><noembed><i>z</noembed>",
            "<isindex><keygen><menuitem>",
            "<ruby><rb>a<rtc><rt>b<rp>c</ruby>",
            "<p><ruby><rt>a</ruby>",
            "<optgroup><option>a<option>b",
            "<object><param><p>x</object>",
            "<marquee><p>a</marquee>b",
            "<applet>x<table></applet>",
            "<a href=x><table><tr><td>y</a>",
            "<li><ul><li>a</li></ul></li>",
        ];

        [Theory]
        [MemberData(nameof(ErrorRecoveryCorpus))]
        public void TheDomParserRecoversFromBadMarkupAsTheBoxParserDoes(string source) => TheDomParserBuildsWhatTheBoxParserDoes(source);

        // The shape of a tree: every node with its kind, namespace, name, attributes (namespace, local name, value) and what is in it, shadow roots and template content too.
        private static string Dump(Node node)
        {
            var text = new System.Text.StringBuilder();
            Write(node, text, 0);
            return text.ToString();

            static void Write(Node node, System.Text.StringBuilder text, int depth)
            {
                text.Append(' ', depth * 2).Append(node.NodeType);
                switch (node)
                {
                    case Element element:
                        text.Append(' ').Append(element.NamespaceURI).Append(' ').Append(element.LocalName);
                        foreach (var attribute in element.Attributes)
                            text.Append(" [").Append(attribute.NamespaceURI).Append('|').Append(attribute.Prefix).Append('|').Append(attribute.LocalName).Append('=').Append(attribute.Value).Append(']');
                        text.AppendLine();
                        if (element.AttachedShadowRoot is { } shadow)
                        {
                            text.Append(' ', depth * 2 + 1).Append("shadow ").Append(shadow.Mode).Append(shadow.DelegatesFocus).Append(shadow.Clonable).Append(shadow.Serializable).Append(shadow.SlotAssignment).AppendLine();
                            foreach (var child in shadow.ChildNodes) Write(child, text, depth + 2);
                        }

                        if (element.Content is { } content)
                        {
                            text.Append(' ', depth * 2 + 1).AppendLine("content");
                            foreach (var child in content.ChildNodes) Write(child, text, depth + 2);
                        }

                        foreach (var child in element.ChildNodes) Write(child, text, depth + 1);
                        break;
                    case CharacterData data:
                        text.Append(' ').Append(data.Data.ReplaceLineEndings("\\n")).AppendLine();
                        break;
                    case DocumentType type:
                        text.Append(' ').Append(type.Name).Append('|').Append(type.PublicId).Append('|').Append(type.SystemId).AppendLine();
                        break;
                    default:
                        text.AppendLine();
                        foreach (var child in node.ChildNodes) Write(child, text, depth + 1);
                        break;
                }
            }
        }

        // The box parser drops comments, so the trees are compared without them.
        private static void RemoveComments(Node node)
        {
            foreach (var child in node.ChildNodes.ToArray())
            {
                if (child is Comment) node.RemoveChild(child);
                else RemoveComments(child);
            }

            // Text that a comment separated is one run once the comment is gone.
            foreach (var child in node.ChildNodes.ToArray())
            {
                if (child is PeachBrackets.Dom.Text { NodeType: NodeType.Text } text && text.PreviousSibling is PeachBrackets.Dom.Text { NodeType: NodeType.Text } previous)
                {
                    previous.AppendData(text.Data);
                    node.RemoveChild(text);
                }
            }

            if (node is Element element)
            {
                if (element.Content is { } content) RemoveComments(content);
                if (element.AttachedShadowRoot is { } shadow) RemoveComments(shadow);
            }
        }

        [Theory]
        [MemberData(nameof(Corpus))]
        public void TheDomParserBuildsWhatTheBoxParserDoes(string source)
        {
            var expected = DomFromBoxes.ParseToDom(source);
            var actual = HtmlDomParser.ParseDocument(source);
            RemoveComments(actual);

            Assert.Equal(Dump(expected), Dump(actual));
            Assert.Equal(expected.Mode, actual.Mode);
        }

        [Fact]
        public void TheDomParserKeepsComments()
        {
            var document = HtmlDomParser.ParseDocument("<!-- before --><!DOCTYPE html><html><!-- in html --><body><p>a<!-- in p -->b</body></html><!-- after -->");

            Assert.Equal(["before", "in html", "in p", "after"], Comments(document));

            static List<string> Comments(Node node)
            {
                var found = new List<string>();
                foreach (var child in node.ChildNodes)
                {
                    if (child is Comment comment) found.Add(comment.Data.Trim());
                    else found.AddRange(Comments(child));
                }

                return found;
            }
        }

        // PEACH_DOM_CORPUS=<dir of .html files>: every file is read both ways, the way the showcase documents are checked before a parser change.
        [Fact]
        public void EveryFileOfTheCorpusDirectoryParsesAsTheBoxesDo()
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
                var expected = DomFromBoxes.ParseToDom(source);
                var actual = HtmlDomParser.ParseDocument(source);
                RemoveComments(actual);
                if (Dump(expected) != Dump(actual) || expected.Mode != actual.Mode)
                {
                    var left = Dump(expected).Split(Environment.NewLine);
                    var right = Dump(actual).Split(Environment.NewLine);
                    var at = Enumerable.Range(0, Math.Min(left.Length, right.Length)).FirstOrDefault(i => left[i] != right[i], Math.Min(left.Length, right.Length));
                    failures.Add($"{Path.GetFileName(file)} line {at}: expected [{(at < left.Length ? left[at].Trim() : "(end)")}] actual [{(at < right.Length ? right[at].Trim() : "(end)")}]");
                }
            }

            Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
        }
    }
}
