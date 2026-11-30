using BenchmarkDotNet.Running;
using PeachBrackets;
using PeachBrackets.Benchmarks;
using PeachBrackets.Html;
using PeachBrackets.Html.Parse;
using PeachDrawing;

// Run from src/ (a Release build; BenchmarkDotNet refuses a Debug one), on a machine with nothing else running:
//
//   dotnet run -c Release --project harness/PeachBrackets.Benchmarks -- --filter "*StyleResolution*"
//
// A shorter, less exact comparison for a machine that is not quiet (the least of several runs is what other work disturbs least; allocations are exact):
//
//   dotnet run -c Release --project harness/PeachBrackets.Benchmarks -- --quick
//
// --check loads and lays out the benchmark document once under every variant and fails when they do not agree on what they produce.
if (args.Length >= 1 && (args[0] == "--quick" || args[0] == "--check"))
{
    var context = new RasterRenderContext();
    await using (var font = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "SourceSans3-Regular.ttf")))
        await context.AddFont(font, "Bench");

    var variants = new (string Name, bool Indexed, bool Cache)[]
    {
        ("string-keyed index (before)", false, false),
        ("indexed rule set + ancestor filter", true, false),
        ("indexed rule set + matched-properties cache", true, true),
    };

    // The cascade has a span of its own (css.cascade), which holds no await, so what one thread allocates between its start and its stop is the cascade's.
    var cascadeMilliseconds = 0.0;
    var cascadeAllocated = 0L;
    var cascadeStartAllocated = 0L;
    var matchedHits = 0L;
    var matchedMisses = 0L;
    var matchedEntries = 0L;
    using var listener = new System.Diagnostics.ActivityListener
    {
        ShouldListenTo = source => source.Name == "PeachBrackets",
        Sample = (ref System.Diagnostics.ActivityCreationOptions<System.Diagnostics.ActivityContext> _) => System.Diagnostics.ActivitySamplingResult.AllData,
        ActivityStarted = activity =>
        {
            if (activity.OperationName == "css.cascade") cascadeStartAllocated = GC.GetAllocatedBytesForCurrentThread();
        },
        ActivityStopped = activity =>
        {
            if (activity.OperationName != "css.cascade") return;
            cascadeMilliseconds = activity.Duration.TotalMilliseconds;
            cascadeAllocated = GC.GetAllocatedBytesForCurrentThread() - cascadeStartAllocated;
            matchedHits = Convert.ToInt64(activity.GetTagItem("matched.hits") ?? 0);
            matchedMisses = Convert.ToInt64(activity.GetTagItem("matched.misses") ?? 0);
            matchedEntries = Convert.ToInt64(activity.GetTagItem("matched.entries") ?? 0);
        },
    };
    System.Diagnostics.ActivitySource.AddActivityListener(listener);

    var documents = new (string Title, string Html)[]
    {
        ("varied: 100 sections (~3000 elements), 300 rules", StyleDocument.Build(100, 300)),
        ("varied: 700 sections (~21000 elements), 2000 rules", StyleDocument.Build(700, 2000)),
        ("repetitive: 4000 rows (~17000 elements), 60 rules", StyleDocument.BuildRepetitive(4000, 60)),
    };

    foreach (var (title, html) in documents)
    {
        Console.WriteLine(title);

        var cascade = variants.Select(_ => new List<double>()).ToArray();
        var load = variants.Select(_ => new List<double>()).ToArray();
        var cascadeBytes = new long[variants.Length];
        var loadBytes = new long[variants.Length];
        var fingerprints = new string[variants.Length];
        var matched = new (long Hits, long Misses, long Entries)[variants.Length];

        // Rounds, each running every variant in turn, so what drifts over a run (the machine, the heap) drifts for all of them alike.
        var runs = args[0] == "--check" ? 1 : 9;
        for (var run = 0; run < runs; run++)
        {
            for (var v = 0; v < variants.Length; v++)
            {
                CssData.UseIndexedRuleSet = variants[v].Indexed;
                DomParser.DisableMatchedPropertiesCache.Value = !variants[v].Cache;

                GC.Collect();
                var before = GC.GetAllocatedBytesForCurrentThread();
                var start = System.Diagnostics.Stopwatch.GetTimestamp();
                using var document = await HtmlDocument.LoadAsync(html, context);
                var elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                loadBytes[v] = GC.GetAllocatedBytesForCurrentThread() - before;
                cascadeBytes[v] = cascadeAllocated;
                matched[v] = (matchedHits, matchedMisses, matchedEntries);

                // The first rounds are the JIT's.
                if (run >= 2 || runs == 1)
                {
                    load[v].Add(elapsed);
                    cascade[v].Add(cascadeMilliseconds);
                }

                // Layout is most of the time of a full render, so it is done once, outside the timers, to check that the variants produce the same pages.
                if (run == 0)
                {
                    using var measuring = context.CreateCanvas(1, 1);
                    await document.LayoutAsync(measuring);
                    fingerprints[v] = $"{document.Pages.Count} pages, {document.Pages.Sum(p => p.HeightPoints):F2} pt";
                }
            }
        }

        for (var v = 0; v < variants.Length; v++)
        {
            cascade[v].Sort();
            load[v].Sort();
            Console.WriteLine($"  {variants[v].Name,-46} cascade least {cascade[v][0],7:F1} median {cascade[v][cascade[v].Count / 2],7:F1} ms {cascadeBytes[v] / 1048576.0,7:F1} MB | load least {load[v][0],7:F1} median {load[v][load[v].Count / 2],7:F1} ms {loadBytes[v] / 1048576.0,7:F1} MB   [{fingerprints[v]}]{(variants[v].Cache ? $" matched-properties: {matched[v].Hits} hits, {matched[v].Misses} misses, {matched[v].Entries} entries" : "")}");

            if (fingerprints[v] != fingerprints[0])
            {
                Console.Error.WriteLine($"  MISMATCH: {variants[v].Name} produced [{fingerprints[v]}], the first variant [{fingerprints[0]}]");
                return 1;
            }
        }
    }

    // querySelectorAll over a loaded document: what the scripting host did before (ask the tree matcher about every element) against ElementQuery.
    CssData.UseIndexedRuleSet = true;
    DomParser.DisableMatchedPropertiesCache.Value = false;
    var queryHtml = StyleDocument.Build(700, 300);
    using var queryDocument = await HtmlDocument.LoadAsync(queryHtml, context);
    var queryRoot = queryDocument.Container.Root!;
    var everyElement = new List<PeachBrackets.Html.Dom.CssBox>();
    void Collect(PeachBrackets.Html.Dom.CssBox box)
    {
        if (box.HtmlTag is not null) everyElement.Add(box);
        foreach (var child in box.Boxes) Collect(child);
    }

    // What the script binding's querySelectorAll did before ElementQuery: walk the boxes (copying each list, as it did) and ask the tree matcher about each element.
    static int OldQuery(PeachBrackets.Html.Dom.CssBox scope, PeachBrackets.Css.ISelector parsed)
    {
        var found = 0;
        foreach (var child in scope.Boxes.ToArray())
        {
            if (child.HtmlTag is null) continue;
            if (CssData.SelectorMatches(parsed, child)) found++;
            found += OldQuery(child, parsed);
        }

        return found;
    }

    Collect(queryRoot);
    Console.WriteLine($"querySelectorAll over {everyElement.Count} elements (least of 80 runs, ms)");
    var stylesheetParser = new PeachBrackets.Css.StylesheetParser();
    foreach (var selector in new[] { ".c3", "section.s3 li > a", "li:nth-child(odd) a.a1", "h2.t1 + ul li", "#p17", "ul:not(.l1) > li:first-child", "li[data-k='1']" })
    {
        var parsed = stylesheetParser.ParseSelector(selector)!;
        var scanned = new List<double>();
        var queried = new List<double>();
        var viaInterface = new List<double>();
        var scannedCount = 0;
        var queriedCount = 0;

        // Every element asked in turn, wherever it sits in the box tree: what a query is meant to find.
        var truthCount = everyElement.Count(element => CssData.SelectorMatches(parsed, element));
        for (var run = 0; run < 80; run++)
        {
            var start = System.Diagnostics.Stopwatch.GetTimestamp();
            scannedCount = OldQuery(queryRoot, parsed);
            scanned.Add(System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds);

            start = System.Diagnostics.Stopwatch.GetTimestamp();
            queriedCount = ElementQuery.QuerySelectorAll(queryRoot, selector).Count;
            queried.Add(System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds);

            ElementQuery.UseBoxWalk = false;
            start = System.Diagnostics.Stopwatch.GetTimestamp();
            var interfaceCount = ElementQuery.QuerySelectorAll(queryRoot, selector).Count;
            viaInterface.Add(System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            ElementQuery.UseBoxWalk = true;
            if (interfaceCount != queriedCount)
            {
                Console.Error.WriteLine("  MISMATCH: the box walk and the interface walk found different numbers of elements");
                return 1;
            }
        }

        Console.WriteLine($"  {selector,-34} old walk {scanned.Min(),7:F2} ms ({scannedCount} found)   ElementQuery {queried.Min(),7:F2} ms ({queriedCount} found)   via interface {viaInterface.Min(),7:F2} ms   every element asked: {truthCount}");

        // The old walk did not look inside the anonymous boxes layout wraps inline content in, so it may find fewer; ElementQuery must find exactly them all.
        if (queriedCount != truthCount || scannedCount > truthCount)
        {
            Console.Error.WriteLine("  MISMATCH: ElementQuery did not find exactly the elements the selector matches");
            return 1;
        }
    }

    return 0;
}

BenchmarkSwitcher.FromAssembly(typeof(StyleDocument).Assembly).Run(args);
return 0;
