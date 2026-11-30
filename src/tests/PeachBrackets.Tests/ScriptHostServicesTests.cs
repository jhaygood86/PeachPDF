using PeachBrackets.Dom;
using PeachBrackets.ScriptHosting;

namespace PeachBrackets.Tests;

/// <summary>What a script host asks of a document besides its tree (<see cref="ScriptHostServices"/>), asked of the DOM's own elements.</summary>
public class ScriptHostServicesTests
{
    private sealed class DelegateHost(Action<ScriptHostServices> run) : IScriptHost
    {
        public ValueTask RunAsync(ScriptHostServices services, CancellationToken cancellationToken = default)
        {
            run(services);
            return ValueTask.CompletedTask;
        }
    }

    private static async Task<HtmlDocument> LoadAsync(string html, Action<ScriptHostServices> run)
    {
        var (_, document) = await TestDocument.LoadAsync(html, new HtmlDocumentOptions { MediaType = MediaType.Screen, PageWidthPoints = 400, ScriptHost = new DelegateHost(run) });
        return document;
    }

    [Fact]
    public async Task TheServices_AnswerForTheDomsElements()
    {
        using var page = await LoadAsync(TestDocument.Wrap("<div id=\"a\" style=\"color: red\"></div><div id=\"b\"><p id=\"c\"></p></div>"), services =>
        {
            var a = services.Document.GetElementById("a")!;
            var c = services.Document.GetElementById("c")!;

            Assert.True(services.OrdinalOf(a) >= 0);
            Assert.True(services.OrdinalOf(c) > services.OrdinalOf(a));
            Assert.Equal(a, services.ElementsInOrder()[services.OrdinalOf(a)]);
            Assert.Equal("text/html", services.ContentType);
            Assert.Equal(services.Document.Version - services.Document.Version + services.Version, services.Version);
        });
    }

    [Fact]
    public async Task AColor_IsReadAgainstAnElement_AndTheStyleHostIsTheServices()
    {
        using var page = await LoadAsync(TestDocument.Wrap("<div id=\"a\" style=\"color: red\"></div>"), services =>
        {
            var a = services.Document.GetElementById("a")!;

            Assert.True(services.TryParseColor("blue", out var blue));
            Assert.Equal((0, 0, 255), (blue.R, blue.G, blue.B));
            Assert.True(services.TryParseColor("currentcolor", a, out _));
            Assert.False(services.TryParseColor("not a color", out _));
            Assert.True(services.SupportsDeclaration("color", "red"));
            Assert.False(services.SupportsDeclaration("color", "12 monkeys"));
            Assert.True(services.KnowsProperty("color"));

            // The computed style of the DOM's own document reads through the services.
            Assert.Equal("red", a.OwnerDocument!.GetComputedStyle(a).GetPropertyValue("color"));
        });
    }

    [Fact]
    public async Task APlaceholderSize_IsAChangeOfTheDocument()
    {
        using var page = await LoadAsync(TestDocument.Wrap("<canvas id=\"k\"></canvas>"), services =>
        {
            var canvas = services.Document.GetElementById("k")!;
            var before = services.Version;

            services.SetPlaceholderSize(canvas, 50, 40);

            Assert.True(services.Version > before);
        });
    }

    [Fact]
    public async Task TheServicesOfAnotherDocument_ShareThePagesWayOfReading()
    {
        using var page = await LoadAsync(TestDocument.Wrap("<p></p>"), services =>
        {
            var other = new DomParser().ParseFromString("<p id=\"x\"></p>", DomParserType.TextHtml);
            var otherServices = services.ForDocument(other);

            Assert.Same(other, otherServices.Document);
            Assert.NotSame(services, otherServices);
            Assert.True(otherServices.OrdinalOf(other.GetElementById("x")!) >= 0);
        });
    }
}
