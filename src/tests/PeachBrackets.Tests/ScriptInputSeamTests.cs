using PeachBrackets.Dom;
using PeachBrackets.ScriptHosting;

namespace PeachBrackets.Tests;

/// <summary>What the engine does with input for a document whose script host does not take it (the default of <see cref="IScriptHost.DispatchInputAsync"/>), or has no host at all.</summary>
public class ScriptInputSeamTests
{
    /// <summary>A host that only runs, and keeps the document alive: every other member is the interface's default.</summary>
    private sealed class RunOnlyHost : IScriptHost
    {
        public ValueTask RunAsync(ScriptHostServices services, CancellationToken cancellationToken = default)
        {
            services.KeepAlive = true;
            return ValueTask.CompletedTask;
        }
    }

    [Fact]
    public async Task AHostThatDoesNotTakeInput_LeavesTheDefaultActionAlone()
    {
        var (context, document) = await TestDocument.LoadAsync(
            TestDocument.Wrap("<p id=\"p\">text</p>"),
            new HtmlDocumentOptions { MediaType = MediaType.Screen, PageWidthPoints = 400, ScriptHost = new RunOnlyHost() });
        using var _ = document;
        using var canvas = context.CreateCanvas(1, 1);

        Assert.True(document.AcceptsScriptInput);
        var result = await document.DispatchScriptInputAsync(document.GetElement("p"), new ScriptInput("click"), canvas);

        Assert.True(result.DefaultAllowed);
        Assert.Empty(result.Navigations);
    }

    [Fact]
    public async Task InputForADocumentWithNoLiveScriptHost_IsRefused()
    {
        var (context, document) = await TestDocument.LoadAsync(
            TestDocument.Wrap("<p id=\"p\">text</p>"), new HtmlDocumentOptions { MediaType = MediaType.Screen, PageWidthPoints = 400 });
        using var _ = document;
        using var canvas = context.CreateCanvas(1, 1);

        Assert.False(document.AcceptsScriptInput);
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await document.DispatchScriptInputAsync(document.GetElement("p"), new ScriptInput("click"), canvas));
    }
}
