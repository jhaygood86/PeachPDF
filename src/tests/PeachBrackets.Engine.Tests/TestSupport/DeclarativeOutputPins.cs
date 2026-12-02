using System.Security.Cryptography;
using System.Text;
using Xunit;

namespace PeachBrackets.Engine.Tests.TestSupport
{
    /// <summary>
    /// What a declarative page comes out as, pinned by two hashes in <c>Declarative/BoxDumps/pins.txt</c>: of the box dump that no font decides (what each box is and every property it
    /// holds, before layout) and of what is written to the PDF (the content stream of every page and the structure tree), which depends on the fonts of the machine and is compared
    /// only with <c>PEACH_PIN_BOX_GEOMETRY=1</c>. <c>PEACH_UPDATE_BOX_DUMPS=1</c> records them again.
    /// </summary>
    internal static class DeclarativeOutputPins
    {
        private static readonly object Gate = new();

        private static string File_([System.Runtime.CompilerServices.CallerFilePath] string path = "") =>
            Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(path))!, "Declarative", "BoxDumps", "pins.txt");

        private static bool Update => Environment.GetEnvironmentVariable("PEACH_UPDATE_BOX_DUMPS") == "1";

        private static bool PinContent => Environment.GetEnvironmentVariable("PEACH_PIN_BOX_GEOMETRY") == "1";

        private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..24];

        /// <summary>Checks (or records) the pins of the page <paramref name="name"/>.</summary>
        public static void Check(string name, IEnumerable<string> styles, IEnumerable<string> content)
        {
            var style = Hash(string.Join("\n##\n", styles));
            var written = Hash(string.Join("\n##\n", content));

            lock (Gate)
            {
                var file = File_();
                var pins = File.Exists(file)
                    ? File.ReadAllLines(file).Where(line => line.Length > 0).Select(line => line.Split('\t')).ToDictionary(parts => parts[0], parts => (Style: parts[1], Content: parts[2]))
                    : [];

                if (Update)
                {
                    pins[name] = (style, written);
                    File.WriteAllLines(file, pins.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => pair.Key + "\t" + pair.Value.Style + "\t" + pair.Value.Content));
                    return;
                }

                Assert.True(pins.TryGetValue(name, out var pin), "No pin for " + name + ": run with PEACH_UPDATE_BOX_DUMPS=1 to record it.");
                Assert.True(pin.Style == style, name + ": the boxes are not what was recorded (" + pin.Style + " now " + style + "); PEACH_UPDATE_BOX_DUMPS=1 records them again.");
                if (PinContent)
                    Assert.True(pin.Content == written, name + ": what is written to the PDF is not what was recorded (" + pin.Content + " now " + written + ").");
            }
        }
    }
}
