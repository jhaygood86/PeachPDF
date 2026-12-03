using PeachBrackets;
using PeachDrawing;
using PeachPDF.Tests.TestSupport;

namespace PeachBrackets.Engine.Tests.Integration;

/// <summary>
/// A details put in the other state by <see cref="HtmlDocument.BeginScratchToggleAsync"/> and put back by <see cref="HtmlDocument.EndScratchToggleAsync"/>, over documents that use what
/// a layout resumed part-way has to account for: the pages up to where the details ends must be those of a document loaded in that state, and the document afterwards the one it was.
////// </summary>
public class ScratchMatrixTests
{
    private const string Lorem = "lorem ipsum dolor sit amet consectetur adipiscing elit sed do eiusmod tempor incididunt ut labore et dolore magna aliqua";

    private const string Base = "* { font-family: 'Test Sans' } html, body { margin: 0 } body { font-size: 10pt } p { margin: 4pt 0 } summary { display: block; background: #ddd; padding: 2pt }";

    public static IEnumerable<object[]> Cases()
    {
        yield return Case("plain", Base, "{BEFORE}<details id=d {OPEN}><summary>S</summary>{CONTENT}</details>{AFTER}");
        yield return Case("widows-orphans-keeps", Base + " p { orphans: 3; widows: 3 } p:nth-child(7n) { break-after: avoid }", "{BEFORE}<details id=d {OPEN}><summary>S</summary>{CONTENT}</details>{AFTER}");
        yield return Case("break-inside-avoid", Base + " p { break-inside: avoid }", "{BEFORE}<details id=d {OPEN}><summary>S</summary>{CONTENT}</details>{AFTER}");
        yield return Case("flex-header", Base + " .hdr { display: flex } .hdr > div { flex: 1 }", "<div class=hdr><div>a</div><div>b</div></div>{BEFORE}<details id=d {OPEN}><summary>S</summary>{CONTENT}</details>{AFTER}");
        yield return Case("flex-after", Base + " .row { display: flex } .row > div { flex: 1 }", "{BEFORE}<details id=d {OPEN}><summary>S</summary>{CONTENT}</details><div class=row><div>a</div><div>b</div></div>{AFTER}");
        yield return Case("grid-after", Base + " .g { display: grid; grid-template-columns: 1fr 1fr }", "{BEFORE}<details id=d {OPEN}><summary>S</summary>{CONTENT}</details><div class=g><p>a</p><p>b</p></div>{AFTER}");
        yield return Case("flex-far", Base + " .row { display: flex } .row > div { flex: 1 }", "{BEFORE}<details id=d {OPEN}><summary>S</summary>{CONTENT}</details>{AFTER}<div class=row><div>a</div><div>b</div></div>");
        yield return Case("block-after", Base + " .row { display: block } .row > div { flex: 1 }", "{BEFORE}<details id=d {OPEN}><summary>S</summary>{CONTENT}</details><div class=row><div>a</div><div>b</div></div>{AFTER}");
        yield return Case("flex-after-bare", Base + " .row { display: flex }", "{BEFORE}<details id=d {OPEN}><summary>S</summary>{CONTENT}</details><div class=row><div>a</div></div>{AFTER}");
        yield return Case("floats", Base + " .f { float: right; width: 60pt }", "{BEFORE}<p class=f>float</p><details id=d {OPEN}><summary>S</summary>{CONTENT}</details>{AFTER}");
        yield return Case("table", Base + " td { border: 1pt solid }", "{BEFORE}<details id=d {OPEN}><summary>S</summary><table><tr><td>a</td><td>b</td></tr><tr><td>c</td><td>d</td></tr></table>{CONTENT}</details>{AFTER}");
        yield return Case("multicol", Base + " .cols { columns: 2 }", "<div class=cols>{BEFORE}<details id=d {OPEN}><summary>S</summary>{CONTENT}</details>{AFTER}</div>");
        yield return Case("counters", Base + " body { counter-reset: c } p::before { counter-increment: c; content: counter(c) '. ' }", "{BEFORE}<details id=d {OPEN}><summary>S</summary>{CONTENT}</details>{AFTER}");
        yield return Case("author-open-rules", Base + " details[open] { background: #cfc } details[open] > summary { font-weight: bold } details:not([open]) + p { color: #900 }", "{BEFORE}<details id=d {OPEN}><summary>S</summary>{CONTENT}</details><p>next</p>{AFTER}");
        yield return Case("container-query", Base + " .box { container-type: inline-size } @container (min-width: 100pt) { .box p { color: #006 } }", "<div class=box>{BEFORE}<details id=d {OPEN}><summary>S</summary>{CONTENT}</details>{AFTER}</div>");
        yield return Case("container-in-details", Base + " .box { container-type: inline-size } @container (min-width: 100pt) { .box p { color: #006; font-size: 12pt } }", "{BEFORE}<details id=d {OPEN}><summary>S</summary><div class=box>{CONTENT}</div></details>{AFTER}");
        yield return Case("named-pages", Base + " @page wide { size: 400pt 200pt } .w { page: wide }", "{BEFORE}<details id=d {OPEN}><summary>S</summary>{CONTENT}</details><div class=w>{AFTER}</div>");
        yield return Case("footnotes", Base + " .fn { float: footnote }", "{BEFORE}<p>x<span class=fn>note one</span></p><details id=d {OPEN}><summary>S</summary><p>y<span class=fn>note two</span></p>{CONTENT}</details><p>z<span class=fn>note three</span></p>{AFTER}");
        yield return Case("target-counter-toc", Base + " a::after { content: ' ' target-counter(attr(href), page) }", "<p><a href='#end'>to the end</a></p>{BEFORE}<details id=d {OPEN}><summary>S</summary>{CONTENT}</details>{AFTER}<p id=end>the end</p>");
        yield return Case("bordered-neighbors", Base + " details { border: 1pt solid #888; padding: 4pt; margin: 6pt 0 }", "{BEFORE}<details id=d {OPEN}><summary>S</summary>{CONTENT}</details><details open><summary>next</summary>{CONTENT}</details><details open><summary>last</summary>{CONTENT}</details>{AFTER}");
        yield return Case("two-details", Base, "{BEFORE}<details id=d {OPEN}><summary>S</summary>{CONTENT}</details><details><summary>other</summary><p>hidden</p></details>{AFTER}");
        yield return Case("nested-details", Base, "{BEFORE}<details id=d {OPEN}><summary>S</summary><details><summary>inner</summary><p>x</p></details>{CONTENT}</details>{AFTER}");
    }

    private static object[] Case(string name, string css, string template) => [name, css, template];

    private static string Build(string template, string open) =>
        template.Replace("{BEFORE}", Paragraphs("b", 28)).Replace("{AFTER}", Paragraphs("a", 28)).Replace("{CONTENT}", Paragraphs("inner", 12)).Replace("{OPEN}", open);

    private static string Paragraphs(string prefix, int count) => string.Concat(Enumerable.Range(0, count).Select(i => $"<p>{prefix}{i} {Lorem}</p>"));

    private static string Html(string css, string body) =>
        "<!DOCTYPE html><html><head><style>" + css + "</style></head><body>" + body + "</body></html>";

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

    private static string Runs(HtmlDocument document, int page) =>
        string.Join("|", document.TextRuns.Where(r => r.PageIndex == page).Select(r => r.Text[..Math.Min(5, r.Text.Length)] + ":" + r.Baseline.ToString("F0")));

    private static string Differences(byte[] a, byte[] b)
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

        return $"{count} pixels, rows {first / 300}..{last / 300}";
    }

    private static void DumpBox(PeachBrackets.Html.Fragments.BoxFragment fragment, int depth, System.Text.StringBuilder into)
    {
        var name = fragment.Box.HtmlTag?.Name ?? (fragment.Box.Text is { } t ? "#text" : "#anon");
        if (fragment.Words.Count > 0 || fragment.Box.HtmlTag is not null)
            into.Append($"[{name} y={fragment.Rect.Y:F0} h={fragment.Rect.Height:F0} w={fragment.Words.Count} l={fragment.Lines.Count} {(fragment.IsFirstFragment ? "F" : "")}{(fragment.IsLastFragment ? "L" : "")}]");
        foreach (var child in fragment.Children)
            DumpBox(child, depth + 1, into);
    }

    private static string Fragments(HtmlDocument document, int page)
    {
        var tree = document.Container.FragmentTree!;
        var fragment = tree.Fragmentainers.FirstOrDefault(f => f.SlotIndex == page);
        var text = new System.Text.StringBuilder();
        if (fragment is not null) DumpBox(fragment.Root, 0, text);
        var all = text.ToString();
        return all.Length > 700 ? all[^700..] : all;
    }

    private static string Describe(PeachBrackets.Html.Fragmentation.BreakToken? token)
    {
        var parts = new List<string>();
        for (var current = token; current is not null; current = (current as PeachBrackets.Html.Fragmentation.BlockBreakToken)?.ChildToken)
        {
            if (current is PeachBrackets.Html.Fragmentation.BlockBreakToken b)
                parts.Add($"{b.Box.HtmlTag?.Name ?? "anon"}[{b.ResumeChildIndex}{(b.IsBreakBefore ? "b" : string.Empty)}]");
            else if (current is PeachBrackets.Html.Fragmentation.InlineBreakToken i)
                parts.Add($"inline(lines {i.CompletedLineCount})");
            else
                parts.Add(current.GetType().Name);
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
            if (slot >= from && slot <= to) text.Add($"{slot}:{Describe(token)}");
        }

        return string.Join(" ## ", text);
    }

    private static string EmitterState(HtmlDocument document)
    {
        var emitter = typeof(PeachBrackets.Html.HtmlContainerInt).GetField("_emitter", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(document.Container)!;
        object F(string name) => emitter.GetType().GetField(name, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(emitter)!;
        var emitted = ((System.Collections.IDictionary)F("_emitted")).Keys.Cast<int>().OrderBy(x => x).ToList();
        var stale = ((System.Collections.IEnumerable)F("_stale")).Cast<int>().OrderBy(x => x).ToList();
        var details = document.GetElement("d")!.Box;
        string B(PeachBrackets.Html.Dom.CssBox box) => $"placedBy {box.GetType().GetField("_placedByPass", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(box)} y {box.Location.Y} bottom {box.ActualBottom} pending {Describe(box.PendingBreakToken)}";
        return $"emitted [{string.Join(",", emitted)}] stale [{string.Join(",", stale)}] last {F("_lastEmittedSlot")} DETAILS {B(details)} SUMMARY {B(details.Boxes[0])}";
    }

    private static bool Same(byte[] a, byte[] b) => a.AsSpan().SequenceEqual(b);

    [Theory]
    [MemberData(nameof(Cases))]
    public Task Opening(string name, string css, string template) => RunAsync(name, css, template, opening: true);

    [Theory]
    [MemberData(nameof(Cases))]
    public Task Closing(string name, string css, string template) => RunAsync(name, css, template, opening: false);

    private static async Task RunAsync(string name, string css, string template, bool opening)
    {
        var (context, document, measuring) = await LoadAsync(Html(css, Build(template, opening ? string.Empty : "open")));
        var (freshContext, fresh, _) = await LoadAsync(Html(css, Build(template, opening ? "open" : string.Empty)));

        var originalPages = document.Pages.Count;
        var originalExtent = document.ContentExtent;
        var original = new List<byte[]>();
        for (var i = 0; i < document.Pages.Count; i++) original.Add(await PageAsync(context, document, i));

        // The last page the details reaches in whichever of the two documents is longer.
        var detailsPage = opening
            ? fresh.TextRuns.Last(r => r.Text.Contains("inner11", StringComparison.Ordinal)).PageIndex
            : fresh.TextRuns.First(r => r.Text == "S").PageIndex;

        var toggle = await document.BeginScratchToggleAsync([(document.GetElement("d")!, opening)], measuring);
        for (var page = 0; page <= Math.Min(detailsPage, fresh.Pages.Count - 1); page++)
        {
            var expected = await PageAsync(freshContext, fresh, page);
            var found = await PageAsync(context, document, page);
            Assert.True(Same(expected, found), $"{name}: page {page} of the scratch state differs from the document loaded {(opening ? "open" : "closed")} (details end on page {detailsPage}; stopped at {document.Container.ScratchStoppedAt?.ResumeSlotIndex}; {Differences(expected, found)}; fresh runs [{Runs(fresh, page)}] scratch runs [{Runs(document, page)}]) FRESH {Fragments(fresh, page)} SCRATCH {Fragments(document, page)} ENTRIES fresh [{Entries(fresh, page - 2, page + 2)}] scratch [{Entries(document, page - 2, page + 2)}] rewinds fresh {fresh.Container.PassRewinds} scratch {document.Container.PassRewinds} RESUME {toggle.Layout?.Slot}/{Describe(toggle.Layout?.Token)} STOP {Describe(document.Container.ScratchStoppedAt)} EMITTER {EmitterState(document)}");
        }

        await document.EndScratchToggleAsync(toggle, measuring);

        Assert.True(originalPages == document.Pages.Count, $"{name}: {originalPages} pages before, {document.Pages.Count} after the restore");
        Assert.Equal(originalExtent, document.ContentExtent);
        for (var i = 0; i < document.Pages.Count; i++)
            Assert.True(Same(original[i], await PageAsync(context, document, i)), $"{name}: page {i} is painted differently after the restore");
    }
}
