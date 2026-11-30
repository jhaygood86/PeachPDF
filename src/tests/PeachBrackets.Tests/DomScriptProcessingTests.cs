using PeachBrackets.Dom;

namespace PeachBrackets.Tests;

/// <summary>The HTML standard's script processing model as the public DOM has it: what runs, in what order, and what the elements say about it.</summary>
public class DomScriptProcessingTests
{
    private sealed class Recorder : IScriptExecutor
    {
        public List<string> Ran { get; } = [];

        public List<string> Seen { get; } = [];

        public bool RunsModules { get; init; }

        public bool LoadsExternalScripts { get; init; } = true;

        public Action<Element>? OnExecute { get; set; }

        public ValueTask<string?> LoadAsync(string address) => ValueTask.FromResult(address.StartsWith("missing", StringComparison.Ordinal) ? null : "external:" + address);

        public void Execute(Element script, string code, string source)
        {
            Ran.Add(source + "=" + code);
            Seen.Add(script.OwnerDocument!.CurrentScript == script ? "current" : "other");
            OnExecute?.Invoke(script);
        }
    }

    private static Document Parse(string body) => Document.ParseHtmlUnsafe("<!DOCTYPE html><html><head></head><body>" + body + "</body></html>");

    // A page parsed with scripting off keeps no script text, so the scripts are put in the way a script puts them: elements that are made and inserted.
    private static Element Script(Document document, string? text = null, params string[] attributes)
    {
        var script = document.CreateElement("script");
        foreach (var attribute in attributes)
        {
            var parts = attribute.Split('=', 2);
            script.SetAttribute(parts[0], parts.Length > 1 ? parts[1] : string.Empty);
        }

        if (text is not null)
        {
            script.TextContent = text;
        }

        document.Body!.AppendChild(script);
        return script;
    }

    [Fact]
    public async Task Scripts_RunInTreeOrder_TheDeferredOnesAfter_AndEachIsCurrentWhileItRuns()
    {
        var document = Parse(string.Empty);
        Script(document, "one");
        Script(document, null, "src=d.js", "defer");
        Script(document, null, "src=b.js");
        Script(document, "two");
        var executor = new Recorder();
        document.ScriptExecutor = executor;

        await document.RunScriptsAsync();

        Assert.Equal(["inline=one", "b.js=external:b.js", "inline=two", "d.js=external:d.js"], executor.Ran);
        Assert.All(executor.Seen, each => Assert.Equal("current", each));
        Assert.Null(document.CurrentScript);
    }

    [Fact]
    public async Task AScriptThatRunsIsStarted_AndASecondRunDoesNothing()
    {
        var document = Parse(string.Empty);
        Script(document, "one");
        var executor = new Recorder();
        document.ScriptExecutor = executor;

        await document.RunScriptsAsync();
        await document.RunScriptsAsync();

        Assert.Single(executor.Ran);
    }

    [Fact]
    public async Task AScriptAScriptAdds_IsFoundAndRun_ButOneMadeByMarkupIsNot()
    {
        var document = Parse("<div id=d></div>");
        Script(document, "first");
        var executor = new Recorder
        {
            OnExecute = script =>
            {
                if (script.TextContent == "first")
                {
                    var added = document.CreateElement("script");
                    added.TextContent = "added";
                    document.Body!.AppendChild(added);
                    document.GetElementById("d")!.InnerHtml = "<script>fromMarkup</script>";
                }
            },
        };
        document.ScriptExecutor = executor;

        await document.RunScriptsAsync();

        Assert.Equal(["inline=first", "inline=added"], executor.Ran);
    }

    [Fact]
    public async Task ACloneOfAScriptThatRan_DoesNotRun()
    {
        var document = Parse(string.Empty);
        Script(document, "one", "id=s");
        var executor = new Recorder();
        document.ScriptExecutor = executor;
        await document.RunScriptsAsync();

        document.Body!.AppendChild(document.GetElementById("s")!.CloneNode(deep: true));
        await document.RunScriptsAsync();

        Assert.Single(executor.Ran);
    }

    [Fact]
    public async Task AnExternalScript_GetsLoadWhenItRan_AndErrorWhenItCannotBeFetched()
    {
        var document = Parse(string.Empty);
        Script(document, null, "id=a", "src=a.js");
        Script(document, null, "id=m", "src=missing.js");
        document.ScriptExecutor = new Recorder();
        var events = new List<string>();
        foreach (var id in new[] { "a", "m" })
        {
            var script = document.GetElementById(id)!;
            script.AddEventListener("load", e => events.Add(id + ":load"));
            script.AddEventListener("error", e => events.Add(id + ":error"));
        }

        await document.RunScriptsAsync();

        Assert.Equal(["a:load", "m:error"], events);
    }

    [Fact]
    public async Task TheLanguageDecidesWhatRuns_AndTheExecutorDecidesModulesAndExternals()
    {
        var document = Parse(string.Empty);
        Script(document, "data", "type=text/plain");
        Script(document, "mod", "type=module");
        Script(document, null, "src=x.js");
        Script(document, "js", "type=text/javascript");
        var executor = new Recorder { RunsModules = false, LoadsExternalScripts = false };
        document.ScriptExecutor = executor;

        await document.RunScriptsAsync();

        Assert.Equal(["inline=js"], executor.Ran);
    }
}
