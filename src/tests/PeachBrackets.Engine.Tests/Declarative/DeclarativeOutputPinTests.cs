using System.Runtime.CompilerServices;
using PeachBrackets.Engine.Tests.TestSupport;
using Xunit;

namespace PeachBrackets.Engine.Tests.Declarative
{
    /// <summary>
    /// What declarative pages come out as, beyond the box dumps of the showcases: each showcase's PDF (content streams and structure tree) and pages that use more of the builders, pinned
    /// (see <see cref="DeclarativeOutputPins"/>). The pins were recorded from pages made when the builders' own boxes still existed beside the DOM, and found equal to them.
    /// </summary>
    public partial class DeclarativeOutputPinTests
    {
        public static IEnumerable<object[]> Slugs() => DeclarativeShowcaseRunner.Slugs();

        [Theory]
        [MemberData(nameof(Slugs))]
        public async Task TheOutputOfAShowcaseIsWhatWasRecorded(string slug)
        {
            var (pages, content) = await DeclarativeShowcaseRunner.BuildAsync(slug);
            DeclarativeOutputPins.Check(slug, pages.Select(page => page.Style), content);
        }

        /// <summary>
        /// The stylesheet showcase with its title rule changed to one that does not declare an inherited property, which the page made before the DOM took over drew the same way:
        /// everything else of it (table cells matched by a compound class, an HTML fragment with a filled slot, the page's margin from <c>@page</c>).
        /// </summary>
        [Fact]
        public Task TheStylesheetShowcaseWithARuleThatDoesNotInherit() =>
            PinAsync(gen => DeclarativeShowcases.StylesheetAndHtml(gen, ".invoice-title { background-color: #2C3E50; }"));

        /// <summary>
        /// A property a style sheet rule sets on an element reaches the text inside it, as in HTML: the builders' boxes took what they inherit when they were made, which is before the
        /// style sheet was matched, so a rule's <c>color</c> never got to the text of the element it was written for.
        /// </summary>
        [Fact]
        public async Task ARuleThatSetsAnInheritedPropertyReachesTheTextInside()
        {
            var (pages, content) = await DeclarativeShowcaseRunner.BuildAsync("declarative_stylesheet_and_html");

            Assert.Contains("   CssBox div text=\"Acme Consulting Services\"\n    color: rgb(44, 62, 80)", pages[0].Style, StringComparison.Ordinal);

            // The text is drawn in the rule's color (0.173 0.243 0.314 rg).
            Assert.Contains("0.173 0.243 0.314 rg", content[0], StringComparison.Ordinal);
        }

        private static async Task PinAsync(Func<PeachPDF.PdfGenerator, Task<PeachPDF.PeachPdfDocument>> build, [CallerMemberName] string name = "")
        {
            var (pages, content) = await DeclarativeShowcaseRunner.BuildAsync(build);
            DeclarativeOutputPins.Check(name, pages.Select(page => page.Style), content);
        }
    }
}
