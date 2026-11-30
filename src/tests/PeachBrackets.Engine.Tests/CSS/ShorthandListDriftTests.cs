using System.Runtime.CompilerServices;
using System.Text.Json;
using PeachBrackets.Css;

namespace PeachBrackets.Engine.Tests.CSS
{
    /// <summary>
    /// <c>css-properties.json</c> names the shorthands its <c>properties</c> array does not hold, and the generated <c>CssStyleDeclaration</c> accessors and <c>CssPropertyNames</c>
    /// are made from that list. It must be the shorthands the CSS-OM registers, no more and no fewer, or a shorthand a script can write would have no attribute.
    /// </summary>
    public class ShorthandListDriftTests
    {
        private static JsonElement Document()
        {
            var path = Path.GetFullPath(Path.Combine(SourceDirectory(), "..", "..", "..", "engine", "PeachBrackets", "css-properties.json"));
            using var doc = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip });
            return doc.RootElement.Clone();
        }

        private static string SourceDirectory([CallerFilePath] string file = "") => Path.GetDirectoryName(file)!;

        [Fact]
        public void TheJsonShorthands_AreTheShorthandsTheFactoryRegistersThatTheJsonHoldsNoOtherWay()
        {
            var root = Document();
            var listed = root.GetProperty("shorthands").EnumerateArray().Select(e => e.GetString()!).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var longhands = root.GetProperty("properties").EnumerateArray().Select(e => e.GetProperty("name").GetString()!).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var registered = PropertyFactory.Instance.ShorthandNames.Where(name => !longhands.Contains(name)).ToHashSet(StringComparer.OrdinalIgnoreCase);

            Assert.Empty(registered.Except(listed));
            Assert.Empty(listed.Except(registered));
        }
    }
}
