using PeachBrackets.Dom;
using PeachBrackets.ScriptHosting;

namespace PeachBrackets.Tests;

/// <summary>What a script host asks of a document besides its tree (<see cref="ScriptHostServices"/>), asked of the DOM's own elements.</summary>
public class ScriptHostServicesTests
{
    private sealed class DelegateHost(Action<ScriptDocument> run) : IScriptHost
    {
        public ValueTask RunAsync(ScriptDocument document, CancellationToken cancellationToken = default)
        {
            run(document);
            return ValueTask.CompletedTask;
        }
    }

    private static async Task<HtmlDocument> LoadAsync(string html, Action<ScriptDocument> run)
    {
        var (_, document) = await TestDocument.LoadAsync(html, new HtmlDocumentOptions { MediaType = MediaType.Screen, PageWidthPoints = 400, ScriptHost = new DelegateHost(run) });
        return document;
    }

    [Fact]
    public async Task TheServices_AreOneObjectForTheDocument_AndAnswerForTheDomsElements()
    {
        using var page = await LoadAsync(TestDocument.Wrap("<div id=\"a\" style=\"color: red\"></div><div id=\"b\"><p id=\"c\"></p></div>"), document =>
        {
            var services = document.Services;
            var a = (Element)document.GetElementById("a")!.AsDomNode;
            var c = (Element)document.GetElementById("c")!.AsDomNode;

            Assert.Same(services, document.Services);
            Assert.True(services.OrdinalOf(a) >= 0);
            Assert.True(services.OrdinalOf(c) > services.OrdinalOf(a));
            Assert.Equal(services.OrdinalOf(a), document.OrdinalOf(document.GetElementById("a")!));
            Assert.Equal("text/html", services.ContentType);
            Assert.Equal(document.Version, services.Version);
        });
    }

    [Fact]
    public async Task AColor_IsReadAgainstAnElement_AndTheStyleHostIsTheServices()
    {
        using var page = await LoadAsync(TestDocument.Wrap("<div id=\"a\" style=\"color: red\"></div>"), document =>
        {
            var services = document.Services;
            var a = (Element)document.GetElementById("a")!.AsDomNode;

            Assert.True(services.TryParseColor("blue", out var blue));
            Assert.Equal((0, 0, 255), (blue.R, blue.G, blue.B));
            Assert.True(services.TryParseColor("currentcolor", a, out var current));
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
        using var page = await LoadAsync(TestDocument.Wrap("<canvas id=\"k\"></canvas>"), document =>
        {
            var services = document.Services;
            var canvas = (Element)document.GetElementById("k")!.AsDomNode;
            var before = services.Version;

            services.SetPlaceholderSize(canvas, 50, 40);

            Assert.True(services.Version > before);
        });
    }
}
