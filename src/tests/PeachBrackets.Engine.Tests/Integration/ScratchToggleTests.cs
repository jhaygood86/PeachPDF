using PeachBrackets;
using PeachDrawing;
using PeachPDF.Tests.TestSupport;
using System.Diagnostics;

namespace PeachBrackets.Engine.Tests.Integration;

public class ScratchToggleTests
{
    private const string Lorem = "lorem ipsum dolor sit amet consectetur adipiscing elit sed do eiusmod tempor incididunt ut labore et dolore magna aliqua";

    private static string Html(string open, int before, int after) =>
        "<!DOCTYPE html><html><head><style>* { font-family: 'Test Sans' } html, body { margin: 0 } body { font-size: 10pt } p { margin: 4pt 0 } summary { display: block; background: #ddd; padding: 2pt }</style></head><body>"
        + string.Concat(Enumerable.Range(0, before).Select(i => $"<p>b{i} {Lorem}</p>"))
        + $"<details id=d {open}><summary>S</summary>" + string.Concat(Enumerable.Range(0, 12).Select(i => $"<p>inner{i} {Lorem}</p>")) + "</details>"
        + string.Concat(Enumerable.Range(0, after).Select(i => $"<p>a{i} {Lorem}</p>"))
        + "</body></html>";

    private static async Task<(RasterRenderContext Context, HtmlDocument Document, RasterCanvas Measuring)> LoadAsync(string html)
    {
        var context = new RasterRenderContext();
        await using var font = File.OpenRead(BundledFonts.Ttf);
        await context.AddFont(font, "Test Sans");
        var document = await HtmlDocument.LoadAsync(html, context, new HtmlDocumentOptions { RecordTextRuns = true, EnableIncrementalUpdates = true, PageWidthPoints = 300, PageHeightPoints = 220 });
        var measuring = context.CreateCanvas(1, 1);
        await document.LayoutAsync(measuring);
        return (context, document, measuring);
    }

    private static async Task<byte[]> PageAsync(RasterRenderContext context, HtmlDocument document, int page)
    {
        var p = document.Pages[page];
        var canvas = context.CreateCanvas((int)Math.Ceiling(p.WidthPoints), (int)Math.Ceiling(p.HeightPoints));
        canvas.DrawRectangle(canvas.GetSolidBrush(PeachDrawing.Core.PaintColor.White), 0, 0, p.WidthPoints, p.HeightPoints);
        await document.PaintPageAsync(page, canvas);
        return canvas.ToPixelBuffer().PremultipliedRgba.ToArray();
    }

    private static string EmitterState(HtmlDocument document)
    {
        var container = document.Container;
        var emitter = typeof(PeachBrackets.Html.HtmlContainerInt).GetField("_emitter", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(container)!;
        object F(string name) => emitter.GetType().GetField(name, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(emitter)!;
        var emitted = ((System.Collections.IDictionary)F("_emitted")).Keys.Cast<int>().OrderBy(x => x).ToList();
        var stale = ((System.Collections.IEnumerable)F("_stale")).Cast<int>().OrderBy(x => x).ToList();
        var printable = new List<string>();
        foreach (System.Collections.DictionaryEntry entry in (System.Collections.IDictionary)F("_emitted"))
        {
            var tuple = entry.Value!;
            var flag = (bool)tuple.GetType().GetField("Item3")!.GetValue(tuple)!;
            if (!flag) printable.Add(entry.Key.ToString()!);
        }

        return $"nonprintable=[{string.Join(",", printable)}] emitted={emitted.Count} [{(emitted.Count > 0 ? emitted[0] + ".." + emitted[^1] : "")}] stale={stale.Count} [{(stale.Count > 0 ? stale[0] + ".." + stale[^1] : "")}] last={F("_lastEmittedSlot")}";
    }

    private static void DumpBox(PeachBrackets.Html.Fragments.BoxFragment fragment, int depth, System.Text.StringBuilder into)
    {
        var name = fragment.Box.HtmlTag?.Name ?? (fragment.Box.Text is { } t ? "#text" : "#anon");
        into.Append($"{new string(' ', depth)}{name} y={fragment.Rect.Y:F1} h={fragment.Rect.Height:F1} words={fragment.Words.Count} lines={fragment.Lines.Count};");
        foreach (var child in fragment.Children.Take(6))
            DumpBox(child, depth + 1, into);
    }

    private static string DumpSlot(HtmlDocument document, int slot)
    {
        var tree = document.Container.FragmentTree!;
        var fragment = tree.Fragmentainers.FirstOrDefault(f => f.SlotIndex == slot);
        if (fragment is null) return "(none)";
        var text = new System.Text.StringBuilder();
        DumpBox(fragment.Root, 0, text);
        return text.ToString();
    }

    private static string Describe(PeachBrackets.Html.Fragmentation.BreakToken? token)
    {
        var parts = new List<string>();
        for (var current = token; current is not null; current = (current as PeachBrackets.Html.Fragmentation.BlockBreakToken)?.ChildToken)
        {
            if (current is PeachBrackets.Html.Fragmentation.BlockBreakToken b)
                parts.Add($"{b.Box.HtmlTag?.Name ?? "anon"}[{b.ResumeChildIndex}{(b.IsBreakBefore ? "b" : string.Empty)}]@{b.ResumeSlotIndex}");
            else
                parts.Add(current.GetType().Name + "@" + current.ResumeSlotIndex);
        }

        return string.Join(">", parts);
    }

    private static string Entries(HtmlDocument document, int from, int to)
    {
        var entries = (System.Collections.IEnumerable)typeof(PeachBrackets.Html.HtmlContainerInt).GetField("_passEntries", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(document.Container)!;
        var text = new List<string>();
        foreach (var entry in entries)
        {
            var slot = (int)entry.GetType().GetField("Item1")!.GetValue(entry)!;
            var token = (PeachBrackets.Html.Fragmentation.BreakToken?)entry.GetType().GetField("Item2")!.GetValue(entry);
            if (slot >= from && slot <= to) text.Add($"{slot}: {Describe(token)}");
        }

        return string.Join(" ## ", text);
    }

    private static bool Same(byte[] a, byte[] b) => a.AsSpan().SequenceEqual(b);

    private static string Where(byte[] a, byte[] b)
    {
        int first = -1, last = -1, count = 0;
        for (var i = 0; i + 3 < Math.Min(a.Length, b.Length); i += 4)
        {
            if (a[i] != b[i] || a[i + 1] != b[i + 1] || a[i + 2] != b[i + 2])
            {
                if (first < 0) first = i / 4;
                last = i / 4;
                count++;
            }
        }

        return $"{count} pixels differ; first at {first % 300},{first / 300}, last at {last % 300},{last / 300}";
    }

    private static string Runs(HtmlDocument document, int upToPage) =>
        string.Join("|", document.TextRuns.Where(r => r.PageIndex <= upToPage).Select(r => $"{r.Text[..Math.Min(6, r.Text.Length)]}@{r.PageIndex}:{r.Baseline:F2}:{r.Bounds.X:F2}"));

    [Theory]
    [InlineData(300, 300)]
    [InlineData(20, 300)]
    [InlineData(300, 20)]
    [InlineData(5, 5)]
    public async Task ScratchOpenMatchesAFreshLoadUpToTheDetails_AndRestoreMatchesTheOriginal(int before, int after)
    {
        var (context, document, measuring) = await LoadAsync(Html(string.Empty, before, after));
        var (freshContext, fresh, _) = await LoadAsync(Html("open", before, after));

        var emitterBefore = EmitterState(document);
        var slot75Before = DumpSlot(document, 75);
        var originalPages = document.Pages.Count;
        var originalExtent = document.ContentExtent;
        var originalRuns = Runs(document, int.MaxValue);
        var originalSample = new List<byte[]>();
        for (var i = 0; i < document.Pages.Count; i += 5) originalSample.Add(await PageAsync(context, document, i));

        var detailsPage = fresh.TextRuns.First(r => r.Text.StartsWith("inner11", StringComparison.Ordinal)).PageIndex;

        var time = Stopwatch.StartNew();
        var toggle = await document.BeginScratchToggleAsync([(document.GetElement("d")!, true)], measuring);
        var beginMs = time.Elapsed.TotalMilliseconds;
        var beginStop = Describe(document.Container.ScratchStoppedAt);
        Assert.NotNull(toggle);

        // While it is in the other state: the pages up to where the details ends are those of the document loaded open.
        for (var page = 0; page <= detailsPage; page += Math.Max(1, detailsPage / 5))
        {
            var fp = await PageAsync(freshContext, fresh, page); var sp = await PageAsync(context, document, page); Assert.True(Same(fp, sp), $"page {page} (details page {detailsPage}) of the scratch state differs from the fresh open document: {Where(fp, sp)}; stopped at {beginStop}; fresh runs on page: {string.Join("|", fresh.TextRuns.Where(r => r.PageIndex == page).Select(r => r.Text[..Math.Min(8, r.Text.Length)] + ":" + r.Baseline.ToString("F1")))} scratch runs: {string.Join("|", document.TextRuns.Where(r => r.PageIndex == page).Select(r => r.Text[..Math.Min(8, r.Text.Length)] + ":" + r.Baseline.ToString("F1")))}");
        }
        Assert.True(Same(await PageAsync(freshContext, fresh, detailsPage), await PageAsync(context, document, detailsPage)), $"the details' last page {detailsPage} differs");

        var emitterDuring = EmitterState(document);
        time.Restart();
        await document.EndScratchToggleAsync(toggle, measuring);
        var endMs = time.Elapsed.TotalMilliseconds;
        var endStop = Describe(document.Container.ScratchStoppedAt);

        Assert.True(originalPages == document.Pages.Count, $"pages {originalPages} -> {document.Pages.Count}; before: {emitterBefore}; during: {emitterDuring}; after: {EmitterState(document)} || slot75 before: {slot75Before} || slot75 after: {DumpSlot(document, 75)}");
        Assert.Equal(originalExtent, document.ContentExtent);
        var k = 0;
        for (var i = 0; i < document.Pages.Count; i += 5)
            Assert.True(Same(originalSample[k++], await PageAsync(context, document, i)), $"page {i} is painted differently after the restore");

    }
}
