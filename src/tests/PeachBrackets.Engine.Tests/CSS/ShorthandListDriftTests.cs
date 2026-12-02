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

namespace PeachBrackets.Engine.Tests.CSS
{
    /// <summary>The longhands the CSS-OM registers must all have an accessor: the JSON's <c>properties</c> and its <c>otherLonghands</c> together are the registered longhands.</summary>
    public class LonghandListDriftTests
    {
        [Fact]
        public void TheJsonLonghands_AreTheLonghandsTheFactoryRegisters()
        {
            var path = Path.GetFullPath(Path.Combine(System.IO.Path.GetDirectoryName(Source())!, "..", "..", "..", "engine", "PeachBrackets", "css-properties.json"));
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
            var known = doc.RootElement.GetProperty("properties").EnumerateArray().Select(e => e.GetProperty("name").GetString()!)
                .Concat(doc.RootElement.GetProperty("otherLonghands").EnumerateArray().Select(e => e.GetString()!)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var registered = PeachBrackets.Css.PropertyFactory.Instance.LonghandNames.ToHashSet(StringComparer.OrdinalIgnoreCase);

            Assert.Empty(registered.Except(known));
        }

        private static string Source([System.Runtime.CompilerServices.CallerFilePath] string file = "") => file;
    }
}
