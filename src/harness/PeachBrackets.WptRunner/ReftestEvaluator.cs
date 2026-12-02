namespace PeachBrackets.WptRunner;

/// <summary>What the evaluator needs from a renderer: where a WPT-relative path lives on disk, and its pixels.</summary>
internal interface IReftestRenderer
{
    string FullPath(string wptPath);

    Task<RgbaImage> RenderAsync(string wptPath);

    /// <summary>
    /// A print reftest's pages, one under the other: the pages <paramref name="pages"/> names (1-based), or every page when null. A renderer with no
    /// paged mode draws the file as it does any other.
    /// </summary>
    Task<RgbaImage> RenderPagesAsync(string wptPath, IReadOnlyList<int>? pages) => RenderAsync(wptPath);
}

internal enum Outcome { Pass, Fail, Blank, Skipped }

/// <summary>The subtests of a testharness.js file: how many passed, of how many it reported.</summary>
internal readonly record struct SubtestCounts(int Pass, int Total);

internal readonly record struct TestResult(Outcome Outcome, string? Reason = null, SubtestCounts? Subtests = null);

/// <summary>Applies the WPT reftest rules to one test: at least one <c>match</c> reference (and its chain) must be equal within the fuzzy allowance and every <c>mismatch</c> reference must differ.</summary>
internal sealed class ReftestEvaluator(IReftestRenderer renderer, string dumpDirectory = "") : IWptEvaluator
{
    private readonly Dictionary<string, ReftestInfo> _infos = [];

    public async Task<TestResult> EvaluateAsync(string wptPath)
    {
        try
        {
            var info = Info(wptPath);
            if (info.SkipReason is not null)
                return new TestResult(Outcome.Skipped, info.SkipReason);
            if (info.Links.Count == 0)
                return new TestResult(Outcome.Skipped, "no reference");

            // A reference that is missing or needs script makes the whole test unrunnable.
            foreach (var link in info.Links)
            {
                if (!Exists(link.Path))
                    return new TestResult(Outcome.Skipped, $"reference file missing: {link.Path}");
                if (Info(link.Path).SkipReason is { } why)
                    return new TestResult(Outcome.Skipped, why);
            }

            var test = await RenderAsync(info, wptPath);
            Dump(wptPath, test);

            var matches = info.Links.Where(l => l.Relation == ReftestRelation.Match).ToList();
            var mismatches = info.Links.Where(l => l.Relation == ReftestRelation.Mismatch).ToList();

            string? failure = null;
            foreach (var link in matches)
            {
                failure = await CheckMatchAsync(info, test, link.Path, [wptPath]);
                if (failure is null)
                    break;
            }

            if (failure is not null)
                return new TestResult(Outcome.Fail, failure);

            foreach (var link in mismatches)
            {
                var reference = await RenderAsync(info, link.Path);
                if (test.Compare(reference) is { } d && FuzzyFor(info, link.Path).Allows(d.MaxDifference, d.DifferingPixels))
                    return new TestResult(Outcome.Fail, $"!= {Name(link.Path)} identical");
            }

            return test.IsBlank() ? new TestResult(Outcome.Blank) : new TestResult(Outcome.Pass);
        }
        catch (Exception e)
        {
            if (Environment.GetEnvironmentVariable("PEACHBRACKETS_WPT_TRACE") == "1")
                Console.Error.WriteLine($"{wptPath}: {e}");

            // Name the root cause, not the engine's wrapper: the wrapper's message alone says nothing about what to fix.
            var root = e;
            while (root.InnerException is { } inner)
                root = inner;
            var cause = root == e ? string.Empty : $" <- {root.GetType().Name}: {root.Message}";
            return new TestResult(Outcome.Fail, $"error: {e.GetType().Name}: {e.Message}{cause}".ReplaceLineEndings(" "));
        }
    }

    private async Task<string?> CheckMatchAsync(ReftestInfo owner, RgbaImage image, string referencePath, HashSet<string> chain)
    {
        var reference = await RenderAsync(owner, referencePath);
        Dump(referencePath, reference);

        var fuzzy = FuzzyFor(owner, referencePath);
        if (image.Compare(reference) is not { } d)
            return $"== {Name(referencePath)} differs (size {image.Width}x{image.Height} vs {reference.Width}x{reference.Height})";
        if (!fuzzy.Allows(d.MaxDifference, d.DifferingPixels))
            return $"== {Name(referencePath)} differs (max {d.MaxDifference}, {d.DifferingPixels} px)";

        // The reference's own match links continue the chain; one that holds is enough, and one already being checked counts as holding.
        var next = Info(referencePath).Links.Where(l => l.Relation == ReftestRelation.Match && !chain.Contains(l.Path)).ToList();
        if (next.Count == 0)
            return null;

        string? last = null;
        foreach (var link in next)
        {
            if (!Exists(link.Path))
                continue;
            last = await CheckMatchAsync(Info(referencePath), reference, link.Path, [.. chain, referencePath]);
            if (last is null)
                return null;
        }

        return last;
    }

    /// <summary>
    /// A print test is compared page by page: its own selected pages against every page of the reference (or the pages the reference itself selects).
    /// </summary>
    private Task<RgbaImage> RenderAsync(ReftestInfo owner, string path)
    {
        if (!owner.IsPaged)
            return renderer.RenderAsync(path);

        return renderer.RenderPagesAsync(path, path == owner.Path ? owner.Pages : Info(path).Pages);
    }

    private static Fuzzy FuzzyFor(ReftestInfo owner, string referencePath) =>
        owner.Fuzzies.TryGetValue(referencePath, out var f) ? f
        : owner.Fuzzies.TryGetValue(string.Empty, out var all) ? all
        : Fuzzy.None;

    private ReftestInfo Info(string path)
    {
        lock (_infos)
        {
            if (!_infos.TryGetValue(path, out var info))
            {
                info = ReftestParser.Parse(path, path == WptRenderer.BlankPage ? string.Empty : File.ReadAllText(renderer.FullPath(path)));
                _infos[path] = info;
            }

            return info;
        }
    }

    /// <summary>Whether the reference exists: a file in the checkout, or <c>about:blank</c>, which every browser has.</summary>
    private bool Exists(string path) => path == WptRenderer.BlankPage || File.Exists(renderer.FullPath(path));

    private static string Name(string path) => path[(path.LastIndexOf('/') + 1)..];

    private void Dump(string path, RgbaImage image)
    {
        if (dumpDirectory.Length == 0)
            return;
        Directory.CreateDirectory(dumpDirectory);
        File.WriteAllBytes(Path.Combine(dumpDirectory, path.Replace('/', '_') + ".png"), PngWriter.Encode(image));
    }
}
