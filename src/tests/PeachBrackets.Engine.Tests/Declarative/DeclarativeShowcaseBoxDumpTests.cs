using System.Runtime.CompilerServices;
using PeachBrackets.Engine.Tests.TestSupport;
using Xunit;

namespace PeachBrackets.Engine.Tests.Declarative
{
    /// <summary>
    /// The safety net under the declarative pages: the 11 declarative showcases are built, and what each page's box tree is (every box, its text, the state it holds beside
    /// its style, every computed property that is not the initial value) is compared with the text recorded in <c>BoxDumps</c>. A change to how declarative pages are made
    /// that must not move a box fails here with the first line that differs.
    /// <para>
    /// To record the files again after a change that is meant to move something: <c>PEACH_UPDATE_BOX_DUMPS=1</c> and run this class, then read the diff. The geometry files
    /// (where layout put each box) depend on the machine's fonts, so they are compared only with <c>PEACH_PIN_BOX_GEOMETRY=1</c>, on the machine that recorded them; without it
    /// geometry is checked as the same on two builds of the page in one process.
    /// </para>
    /// </summary>
    public class DeclarativeShowcaseBoxDumpTests
    {
        private static string Directory([CallerFilePath] string path = "") => Path.Combine(Path.GetDirectoryName(path)!, "BoxDumps");

        private static bool Update => Environment.GetEnvironmentVariable("PEACH_UPDATE_BOX_DUMPS") == "1";

        private static bool PinGeometry => Environment.GetEnvironmentVariable("PEACH_PIN_BOX_GEOMETRY") == "1";

        private static string Join(IEnumerable<string> pages) =>
            string.Join("", pages.Select((page, index) => "## page " + (index + 1) + "\n" + page));

        public static IEnumerable<object[]> Slugs() => DeclarativeShowcaseRunner.Slugs();

        [Theory]
        [MemberData(nameof(Slugs))]
        public async Task TheBoxesOfAShowcaseAreWhatWasRecorded(string slug)
        {
            var pages = await DeclarativeShowcaseRunner.DumpAsync(slug, fromDom: true);
            Assert.NotEmpty(pages);

            Check(Path.Combine(Directory(), slug + ".style.txt"), Join(pages.Select(page => page.Style)), pin: true);
            Check(Path.Combine(Directory(), slug + ".geometry.txt"), Join(pages.Select(page => page.Geometry)), pin: PinGeometry);
        }

        [Theory]
        [MemberData(nameof(Slugs))]
        public async Task ABuildOfAShowcaseIsTheSameAsAnotherInTheSameProcess(string slug)
        {
            var first = await DeclarativeShowcaseRunner.DumpAsync(slug, fromDom: true);
            var second = await DeclarativeShowcaseRunner.DumpAsync(slug, fromDom: true);

            Assert.Equal(Join(first.Select(page => page.Style)), Join(second.Select(page => page.Style)));
            Assert.Equal(Join(first.Select(page => page.Geometry)), Join(second.Select(page => page.Geometry)));
        }

        private static void Check(string file, string actual, bool pin)
        {
            if (Update)
            {
                File.WriteAllText(file, actual);
                return;
            }

            if (!pin)
                return;

            Assert.True(File.Exists(file), "No recorded dump " + file + ": run with PEACH_UPDATE_BOX_DUMPS=1 to make it.");
            var expected = File.ReadAllText(file).Replace("\r\n", "\n", StringComparison.Ordinal);
            if (expected == actual)
                return;

            var expectedLines = expected.Split('\n');
            var actualLines = actual.Split('\n');
            var at = 0;
            while (at < expectedLines.Length && at < actualLines.Length && expectedLines[at] == actualLines[at])
                at++;

            Assert.Fail($"{Path.GetFileName(file)} differs at line {at + 1}: recorded '{(at < expectedLines.Length ? expectedLines[at] : "<end>")}' now '{(at < actualLines.Length ? actualLines[at] : "<end>")}'");
        }
    }
}
