using BenchmarkDotNet.Attributes;
using PeachBrackets.Html;
using PeachBrackets.Html.Parse;
using PeachDrawing;

namespace PeachBrackets.Benchmarks;

/// <summary>
/// Loading a document parses it and runs the whole cascade; layout is not asked for, so the time and allocations are the style resolution and the
/// parse that feeds it. The three variants differ only in how rules are found and whether a style may be taken from the matched-properties cache.
/// </summary>
[MemoryDiagnoser]
[SimpleJob(warmupCount: 2, iterationCount: 8)]
public class StyleResolutionBenchmarks
{
    private RasterRenderContext _context = null!;
    private string _html = null!;

    /// <summary>The number of sections; each holds a list of eight items with a link and an inline element, about 30 elements.</summary>
    [Params(100, 700)]
    public int Sections { get; set; }

    [Params(300, 2000)]
    public int Rules { get; set; }

    [GlobalSetup]
    public async Task Setup()
    {
        _context = new RasterRenderContext();
        await using var font = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "SourceSans3-Regular.ttf"));
        await _context.AddFont(font, "Bench");
        _html = StyleDocument.Build(Sections, Rules);
    }

    private async Task<int> LoadAsync(bool indexedRuleSet, bool matchedPropertiesCache)
    {
        CssData.UseIndexedRuleSet = indexedRuleSet;
        DomParser.DisableMatchedPropertiesCache.Value = !matchedPropertiesCache;
        using var document = await HtmlDocument.LoadAsync(_html, _context);
        return document.Metadata is null ? 0 : 1;
    }

    [Benchmark(Baseline = true, Description = "string-keyed index (before)")]
    public Task<int> Legacy() => LoadAsync(indexedRuleSet: false, matchedPropertiesCache: false);

    [Benchmark(Description = "indexed rule set + ancestor filter")]
    public Task<int> Indexed() => LoadAsync(indexedRuleSet: true, matchedPropertiesCache: false);

    [Benchmark(Description = "indexed rule set + matched-properties cache")]
    public Task<int> IndexedWithCache() => LoadAsync(indexedRuleSet: true, matchedPropertiesCache: true);
}
