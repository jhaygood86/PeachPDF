using PeachBrackets.ScriptHosting;

namespace PeachBrackets.Scripting.Tests;

/// <summary>Small corners of what the script runtime gives a page: supported tokens, a script address that throws, and what the document writes.</summary>
public class ScriptRuntimeGapTests
{
    private static async Task<(List<string> Texts, CollectingLogger Logger)> RunAsync(string body, string script)
    {
        var logger = new CollectingLogger();
        var context = await TestDocument.NewContextAsync();
        var options = new HtmlDocumentOptions
        {
            MediaType = MediaType.Screen,
            PageWidthPoints = 400,
            ScriptHost = new JintScriptHost(new JintScriptOptions { Logger = logger }),
            MeasuringCanvasFactory = () => context.CreateCanvas(1, 1),
        };
        using var document = await HtmlDocument.LoadAsync(TestDocument.Wrap(body + "<script>" + script + "</script>"), context, options);
        return (logger.Texts, logger);
    }

    private static async Task<List<string>> LogAsync(string body, string script)
    {
        var (texts, logger) = await RunAsync(body, script);
        Assert.True(logger.Errors.Count == 0, string.Join(" / ", logger.Errors));
        return texts;
    }

    [Fact]
    public async Task TokenListSupports_AnswersForTheAttributesThatDefineSupportedTokens_AndThrowsForTheRest()
    {
        var log = await LogAsync("<a id='a' href='x'>a</a><iframe id='f'></iframe><link id='l' rel='stylesheet'><div id='d' class='k'></div>", """
            function name(f) { try { return String(f()); } catch (e) { return e.name; } }
            var a = document.getElementById('a'), f = document.getElementById('f'), l = document.getElementById('l'), d = document.getElementById('d');
            Log.info([
              name(function () { return a.relList.supports('noopener'); }),
              name(function () { return a.relList.supports('NOREFERRER'); }),
              name(function () { return a.relList.supports('nofollow'); }),
              name(function () { return l.relList.supports('stylesheet'); }),
              name(function () { return l.relList.supports('bogus'); }),
              name(function () { return f.sandbox.supports('allow-forms'); }),
              name(function () { return f.sandbox.supports('allow-nothing'); }),
              name(function () { return d.classList.supports('k'); }),
            ].join(' '));
            """);

        Assert.Equal(["true true false true false true false TypeError"], log);
    }

    [Fact]
    public async Task ALinkWhoseScriptAddressThrows_ReportsTheErrorAndTheClickCarriesOn()
    {
        var (texts, logger) = await RunAsync("<a id='bad' href=\"javascript:throw new Error('boom')\">x</a><a id='good' href=\"javascript:Log.info(%27ran%27)\">y</a>", """
            document.getElementById('bad').click();
            document.getElementById('good').click();
            Log.info('after');
            """);

        Assert.Equal(["ran", "after"], texts);
        Assert.Contains(logger.Errors, error => error.Contains("boom", StringComparison.Ordinal));
    }

    [Fact]
    public async Task DocumentWrite_AddsToTheBody_UnlessTheDocumentWasOpenedForWriting()
    {
        var log = await LogAsync("<p id='p'>p</p>", """
            document.write('<b id="w">written</b>');
            Log.info(document.getElementById('w') ? document.getElementById('w').textContent + ' ' + document.body.lastElementChild.id : 'missing');
            """);

        Assert.Equal(["written w"], log);
    }

    [Fact]
    public async Task ATemplateContentGetter_GivesNothingForAnElementThatIsNotATemplate()
    {
        var log = await LogAsync("<div id='d'>d</div>", """
            var tpl = document.createElement('template');
            var content = Object.getOwnPropertyDescriptor(Object.getPrototypeOf(tpl), 'content').get;
            Log.info([content.call(tpl) !== null, String(content.call(document.getElementById('d')))].join(' '));
            """);

        Assert.Equal(["true null"], log);
    }

    [Fact]
    public async Task AdoptingAShadowRootOrADocument_IsRefused()
    {
        var log = await LogAsync("<div id='h'></div>", """
            function name(f) { try { f(); return 'none'; } catch (e) { return e.name; } }
            var root = document.getElementById('h').attachShadow({ mode: 'open' });
            Log.info([name(function () { document.adoptNode(root); }), name(function () { document.adoptNode(document); }), name(function () { document.importNode(root); })].join(' '));
            """);

        Assert.Equal(["HierarchyRequestError NotSupportedError NotSupportedError"], log);
    }

    [Fact]
    public async Task ADocumentWithNoDocumentType_ReportsQuirksMode_ToItsScripts()
    {
        var logger = new CollectingLogger();
        var context = await TestDocument.NewContextAsync();
        var options = new HtmlDocumentOptions
        {
            MediaType = MediaType.Screen,
            PageWidthPoints = 400,
            ScriptHost = new JintScriptHost(new JintScriptOptions { Logger = logger }),
            MeasuringCanvasFactory = () => context.CreateCanvas(1, 1),
        };
        using var document = await HtmlDocument.LoadAsync(
            "<html><body><p id='p'>text</p><script>document.body.appendChild(document.createTextNode('')); Log.info(document.compatMode);</script></body></html>", context, options);

        Assert.Equal(["BackCompat"], logger.Texts);
    }
}
