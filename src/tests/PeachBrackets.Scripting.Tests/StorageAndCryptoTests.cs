using PeachBrackets.ScriptHosting;

namespace PeachBrackets.Scripting.Tests;

/// <summary>Web Storage and the random part of Web Crypto, which a real page's startup scripts reach for first.</summary>
public class StorageAndCryptoTests
{
    private static async Task<List<string>> LogAsync(string script)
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
        using var document = await HtmlDocument.LoadAsync(TestDocument.Wrap("<script>" + script + "</script>"), context, options);
        Assert.True(logger.Errors.Count == 0, string.Join(" / ", logger.Errors));
        return logger.Texts;
    }

    [Fact]
    public async Task LocalStorage_KeepsStrings_ByMethodAndByProperty()
    {
        var log = await LogAsync("""
            localStorage.setItem('a', 1);
            localStorage.b = 'two';
            sessionStorage.setItem('a', 'other');
            var seen = [localStorage.getItem('a'), localStorage.a, localStorage['b'], localStorage.getItem('missing'), localStorage.length, localStorage.key(0), localStorage.key(5), sessionStorage.getItem('a')];
            localStorage.removeItem('a');
            delete localStorage.b;
            Log.info(JSON.stringify(seen) + ' ' + localStorage.length + ' ' + (localStorage instanceof Storage) + ' ' + ('a' in localStorage));
            localStorage.setItem('x', 'y'); localStorage.clear();
            Log.info(localStorage.length);
            """);

        Assert.Equal(["[\"1\",\"1\",\"two\",null,2,\"a\",null,\"other\"] 0 true false", "0"], log);
    }

    [Fact]
    public async Task Crypto_FillsIntegerArraysAndMakesUuids()
    {
        var log = await LogAsync("""
            var a = crypto.getRandomValues(new Uint8Array(32)), b = crypto.getRandomValues(new Uint32Array(4));
            var id = crypto.randomUUID();
            var errors = [];
            try { crypto.getRandomValues(new Float32Array(2)); } catch (e) { errors.push(e.name); }
            try { crypto.getRandomValues(new Uint8Array(70000)); } catch (e) { errors.push(e.name); }
            Log.info([a.length, b.length, a.some(function (x) { return x !== 0; }), /^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/.test(id), id !== crypto.randomUUID(), errors.join(',')].join(' '));
            """);

        Assert.Equal(["32 4 true true true TypeError,QuotaExceededError"], log);
    }

    [Fact]
    public async Task Performance_AnswersTheLegacyNavigationTiming()
    {
        var log = await LogAsync("Log.info(typeof performance.timing.navigationStart + ' ' + (performance.timing.loadEventEnd - performance.timing.navigationStart) + ' ' + performance.getEntries().length);");

        Assert.Equal(["number 0 0"], log);
    }
}
