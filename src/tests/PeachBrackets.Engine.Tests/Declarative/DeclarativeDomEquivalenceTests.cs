using System.Globalization;
using System.Text.RegularExpressions;
using PeachBrackets.Engine.Tests.TestSupport;
using Xunit;

namespace PeachBrackets.Engine.Tests.Declarative
{
    /// <summary>
    /// A declarative page has two descriptions: the boxes its builders make directly, and the DOM they keep beside them. These tests make each showcase page from both and
    /// compare what comes out: the box trees line by line (what each box is, its state and every computed property, before layout), and the content stream of every page of the
    /// PDF each one is written to, which is where text, backgrounds, borders and tags all end up.
    /// <para>
    /// Two things are said differently by the descriptions on purpose and are left out of the comparison (see <see cref="DeclarativeBoxDump.Style"/>): a run of text is a
    /// child box of its element in the DOM and is held by the element in the builders' boxes, and the colors the cascade resolves from <c>currentcolor</c> are resolved. Numbers
    /// are compared to three decimals: the builders keep a length as the text it was given and the DOM reads it into a 32-bit float.
    /// </para>
    /// </summary>
    public partial class DeclarativeDomEquivalenceTests
    {
        public static IEnumerable<object[]> Slugs() => DeclarativeShowcaseRunner.Slugs().Where(slug => (string)slug[0] != "declarative_stylesheet_and_html");

        [Theory]
        [MemberData(nameof(Slugs))]
        public async Task TheDomOfAShowcaseMakesTheBoxesTheBuildersMade(string slug)
        {
            var differences = await CompareAsync(DeclarativeShowcaseRunner.Showcases[slug]);
            Assert.True(differences.Count == 0, slug + ":\n" + string.Join("\n", differences.Take(80)));
        }

        /// <summary>
        /// The stylesheet showcase, with the one rule it declares an inherited property in (the title's <c>color</c>) made one that declares a background: everything else of it
        /// (table cells matched by a compound class, an HTML fragment with a filled slot, the page's margin from <c>@page</c>) comes out the same from both.
        /// </summary>
        [Fact]
        public async Task TheDomOfTheStylesheetShowcaseMakesTheBoxesTheBuildersMadeWhenTheRuleDoesNotInherit()
        {
            var differences = await CompareAsync(gen => DeclarativeShowcases.StylesheetAndHtml(gen, ".invoice-title { background-color: #2C3E50; }"));
            Assert.True(differences.Count == 0, "stylesheet showcase:\n" + string.Join("\n", differences.Take(80)));
        }

        /// <summary>
        /// Where the two descriptions differ in what the page looks like. A property a style sheet rule sets on an element reaches the text inside it from the DOM, as in HTML:
        /// the boxes of the builders took what they inherit when they were made, which is before the style sheet was matched, so a rule's <c>color</c> never got to the text of
        /// the element it was written for.
        /// </summary>
        [Fact]
        public async Task ARuleThatSetsAnInheritedPropertyReachesTheTextInsideFromTheDomAndNotFromTheBuildersBoxes()
        {
            var (direct, directContent) = await DeclarativeShowcaseRunner.BuildAsync("declarative_stylesheet_and_html", fromDom: false, comparable: true);
            var (fromDom, domContent) = await DeclarativeShowcaseRunner.BuildAsync("declarative_stylesheet_and_html", fromDom: true, comparable: true);

            Assert.DoesNotContain("color: rgb(44, 62, 80)\n    display: inline\n    font-size: 16pt", direct[0].Style, StringComparison.Ordinal);
            Assert.Contains("   CssBox div text=\"Acme Consulting Services\"\n    color: rgb(44, 62, 80)", fromDom[0].Style, StringComparison.Ordinal);

            // The text is drawn in the rule's color from the DOM (0.173 0.243 0.314 rg) and in black from the builders' boxes.
            Assert.Contains("0.173 0.243 0.314 rg", domContent[0], StringComparison.Ordinal);
            Assert.DoesNotContain("0.173 0.243 0.314 rg", directContent[0], StringComparison.Ordinal);
        }

        private static async Task<List<string>> CompareAsync(Func<PeachPDF.PdfGenerator, Task<PeachPDF.PeachPdfDocument>> build)
        {
            var (direct, directContent) = await DeclarativeShowcaseRunner.BuildAsync(build, fromDom: false, comparable: true);
            var (fromDom, domContent) = await DeclarativeShowcaseRunner.BuildAsync(build, fromDom: true, comparable: true);

            var differences = new List<string>();
            if (direct.Count != fromDom.Count || directContent.Count != domContent.Count)
            {
                differences.Add($"pages: direct {direct.Count} (PDF {directContent.Count}), dom {fromDom.Count} (PDF {domContent.Count})");
                return differences;
            }

            for (var page = 0; page < directContent.Count; page++)
                differences.AddRange(Differences(page == directContent.Count - 1 ? "structure tree" : "pdf content", page, Rounded(directContent[page]).Replace(' ', '\n'), Rounded(domContent[page]).Replace(' ', '\n')));

            for (var page = 0; page < direct.Count; page++)
                differences.AddRange(Differences("style", page, Rounded(direct[page].Style), Rounded(fromDom[page].Style)));

            return differences;
        }

        private static string Rounded(string text) =>
            Number().Replace(text, match => double.Parse(match.Value, CultureInfo.InvariantCulture).ToString("0.###", CultureInfo.InvariantCulture));

        [GeneratedRegex(@"-?\d+\.\d+")]
        private static partial Regex Number();

        // The first line the two texts differ at, with the lines around it, and how many lines differ in all.
        private static IEnumerable<string> Differences(string what, int page, string direct, string fromDom)
        {
            var a = direct.Split('\n');
            var b = fromDom.Split('\n');
            var first = -1;
            var count = 0;
            for (var i = 0; i < Math.Max(a.Length, b.Length); i++)
            {
                if ((i < a.Length ? a[i] : "<end>") == (i < b.Length ? b[i] : "<end>"))
                    continue;

                count++;
                if (first < 0) first = i;
            }

            if (first < 0)
                yield break;

            yield return $"{what} p{page + 1}: {count} differing lines, the first at {first + 1}";
            for (var i = Math.Max(0, first - 3); i < Math.Min(Math.Max(a.Length, b.Length), first + 4); i++)
                yield return $"    {i + 1}: direct '{(i < a.Length ? a[i] : "<end>")}' | dom '{(i < b.Length ? b[i] : "<end>")}'";
        }
    }
}
