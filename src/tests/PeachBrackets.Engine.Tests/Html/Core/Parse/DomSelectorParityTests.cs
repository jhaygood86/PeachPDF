using PeachBrackets.Css;
using PeachBrackets.Dom;
using PeachBrackets.Html;
using PeachBrackets.Html.Dom;
using PeachBrackets.Html.Parse;
using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace PeachBrackets.Engine.Tests.Html.Core.Parse
{
    /// <summary>
    /// A selector matches the elements of a DOM exactly as it matches the boxes of the same markup: the one selector engine answers a script's
    /// <c>querySelector</c>, <c>matches</c> and <c>closest</c> over either tree.
    /// </summary>
    public class DomSelectorParityTests
    {
        private const string Page = """
            <!DOCTYPE html>
            <html lang="en"><head><title>t</title></head>
            <body class="page wide" id="top">
              <header id=h><h1 class="title big">Title</h1><nav><a href="/a" class=x>one</a> <a class="y z">two</a> <a href="#f">three</a></nav></header>
              <main data-role="main" data-n=3>
                <p class="first">Hello <b>bold</b> <i>it</i></p><p>Second</p><p></p><p> </p><p><!-- c --></p>
                <ul><li>a</li><li class=sel>b</li><li>c</li><li>d</li><li>e</li></ul>
                <form id=f action="/x"><fieldset disabled><legend><input id=in1 name=n1></legend><input id=in2 type=checkbox checked><input id=in3 type=text readonly placeholder=p>
                  <select id=s><option selected>1<option disabled>2<optgroup disabled label=g><option>3</optgroup></select></fieldset>
                  <input id=in4 type=text required placeholder="ph"><textarea id=ta required></textarea><input type=hidden id=hid><button id=b disabled>b</button><input id=in5 value="v" placeholder=q>
                </form>
                <table><thead><tr><th>h</th></tr></thead><tbody><tr><td>1</td><td lang=fr dir=rtl>2</td></tr></tbody></table>
                <div contenteditable=true id=ce>e</div><div contenteditable=false id=nce>n</div><details open id=d><summary>s</summary>x</details>
                <svg id=sv viewBox="0 0 1 1"><circle class=c r=1 /><g><rect id=r /></g></svg><math><mi class=m>x</mi></math>
                <span id=SpanID class="Mixed Case">s</span><div hidden></div><dialog open></dialog><template id=t><p>in template</p></template>
              </main>
              <footer><p>© 2026</p></footer>
            </body></html>
            """;

        private static readonly string[] Selectors =
        [
            "*", "p", "P", "div", "a", "a[href]", "a:link", "a:any-link", "[href^='/']", "[href$='f']", "[href*='a']", "[class~=y]", "[class|=page]", "[data-role='MAIN' i]", "[data-n=3]",
            ".title", ".big.title", "h1.title.big", "#top", "#h", "#SpanID", ".Mixed", ".mixed", "#spanid", "body > main", "main p", "h1 + nav", "header ~ main", "ul > li + li", "li ~ li",
            ":root", "html:root", "body:root", ":empty", "p:empty", "li:first-child", "li:last-child", "li:nth-child(2)", "li:nth-child(2n+1)", "li:nth-last-child(2)", "li:nth-of-type(odd)",
            "li:only-child", "p:first-of-type", "p:last-of-type", "p:only-of-type", "li:not(.sel)", "li:is(.sel, :last-child)", "li:where(:first-child)", "ul:has(.sel)", "main:has(> p)", "p:has(b, i)",
            ":checked", "input:checked", "option:checked", ":disabled", ":enabled", "input:disabled", "input:enabled", "fieldset:disabled", "option:disabled", "button:disabled", "select:enabled",
            ":required", ":optional", "input:required", "textarea:required", ":read-only", ":read-write", "input:read-write", "input:read-only", "div:read-write", "[contenteditable]:read-write",
            ":placeholder-shown", "input:placeholder-shown", ":open", "details:open", "dialog:open", ":popover-open", ":hover", ":focus", ":active", ":focus-within", ":visited", ":target",
            "td:lang(fr)", ":lang(en)", "td:dir(rtl)", ":dir(ltr)", "circle", "svg circle", "svg|circle", "g > rect", "rect#r", ".c", "mi", "mi.m", "math mi", "svg .c", "SVG", "Circle",
            "template p", "main p:nth-child(2)", "tr > td:nth-child(2)", "td:last-child", "th", "input[type=checkbox]", "input[type='text' i]", "input:not([type])", "input:not([type=hidden])",
            "p:nth-child(-n+2)", "p:nth-last-of-type(1)", ":not(p)", ":is(h1, h2, h3)", "p, li", "a:not([href]):not(.x)", "ul li:nth-child(odd):not(.sel)", "body *", "body > *", "main > :first-child",
        ];

        private static List<CssBox> Elements(CssBox box)
        {
            var found = new List<CssBox>();
            Collect(box);
            return found;

            void Collect(CssBox parent)
            {
                foreach (var child in parent.Boxes)
                {
                    if (child.HtmlTag is not null)
                    {
                        found.Add(child);
                        Collect(child);
                    }
                }
            }
        }

        private static List<PeachBrackets.Dom.Element> Elements(Node node)
        {
            var found = new List<PeachBrackets.Dom.Element>();
            Collect(node);
            return found;

            void Collect(Node parent)
            {
                foreach (var child in (parent as PeachBrackets.Dom.Element)?.Content?.ChildNodes ?? parent.ChildNodes)
                {
                    if (child is PeachBrackets.Dom.Element element)
                    {
                        found.Add(element);
                        Collect(element);
                    }
                }
            }
        }

        private static (CssBox Boxes, PeachBrackets.Dom.Document Document) Parse(string html)
        {
            var mathAsBoxes = HtmlParser.ParseMathAsBoxes.Value;
            var keepText = HtmlParser.KeepMathTokenText.Value;
            HtmlParser.ParseMathAsBoxes.Value = true;
            HtmlParser.KeepMathTokenText.Value = true;
            try
            {
                return (HtmlParser.ParseDocument(html, out _, null, document: true), HtmlDomParser.ParseDocument(html));
            }
            finally
            {
                HtmlParser.ParseMathAsBoxes.Value = mathAsBoxes;
                HtmlParser.KeepMathTokenText.Value = keepText;
            }
        }

        [Theory]
        [InlineData(DocumentMode.NoQuirks)]
        [InlineData(DocumentMode.Quirks)]
        public void EverySelectorMatchesTheSameElementsInBothTrees(DocumentMode mode)
        {
            var html = mode == DocumentMode.Quirks ? Page.Replace("<!DOCTYPE html>", string.Empty) : Page;
            var (boxes, document) = Parse(html);
            var boxElements = Elements(boxes);
            var domElements = Elements(document);
            Assert.Equal(boxElements.Count, domElements.Count);
            Assert.Equal(boxElements.Select(b => b.HtmlTag!.Name), domElements.Select(e => e.LocalName));

            // The boxes of a document are matched with the container's mode, which a bare parse has none of: quirks is what the DOM's own mode says.
            var parser = new StylesheetParser();
            var differences = new List<string>();
            foreach (var selector in Selectors)
            {
                var parsed = parser.ParseSelector(selector);
                if (parsed is null) continue;

                for (var i = 0; i < boxElements.Count; i++)
                {
                    // What is in a template is not in the document's tree: a selector never reaches it from outside (the box tree keeps it as children).
                    if (InTemplateContent(domElements[i])) continue;

                    var expected = CssData.SelectorMatches(parsed, boxElements[i]);
                    var actual = CssData.SelectorMatches(parsed, domElements[i]);

                    // Two places the box tree is wrong and the DOM is right: :read-only is for HTML elements (an SVG circle is not one), and a template, whose
                    // children are its content and not its own, is empty.
                    if (selector == ":read-only" && !domElements[i].IsHtmlElement) expected = false;
                    if (selector == ":empty" && domElements[i].LocalName == "template") expected = true;

                    if (expected != actual && !(mode == DocumentMode.Quirks && IsCaseOfClassOrId(selector)))
                        differences.Add($"{selector} on <{domElements[i].LocalName}#{domElements[i].Id}> #{i}: boxes {expected}, dom {actual}");
                }
            }

            Assert.True(differences.Count == 0, string.Join(Environment.NewLine, differences.Take(40)));
        }

        private static bool InTemplateContent(PeachBrackets.Dom.Element element)
        {
            for (var node = element.ParentNode; node is not null; node = node.ParentNode)
            {
                if (node is DocumentFragment and not ShadowRoot) return true;
            }

            return false;
        }

        // A bare box tree has no container to say it is in quirks mode, so class and id case-folding differs only in that harness, not in the engines.
        private static bool IsCaseOfClassOrId(string selector) => selector.Contains(".mixed") || selector.Contains("#spanid");

        [Fact]
        public void AnElementMatchesIdsAndClassesIgnoringCaseInQuirksModeOnly()
        {
            var quirks = HtmlDomParser.ParseDocument("<div id=A class=B></div>");
            var standards = HtmlDomParser.ParseDocument("<!DOCTYPE html><div id=A class=B></div>");
            var parser = new StylesheetParser();

            Assert.True(CssData.SelectorMatches(parser.ParseSelector("#a.b")!, quirks.GetElementById("A")!));
            Assert.False(CssData.SelectorMatches(parser.ParseSelector("#a.b")!, standards.GetElementById("A")!));
            Assert.True(CssData.SelectorMatches(parser.ParseSelector("#A.B")!, standards.GetElementById("A")!));
        }
    }
}
