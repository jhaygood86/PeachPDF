using PeachDrawing;
using PeachDrawing.Core;

namespace PeachBrackets.Tests;

/// <summary>
/// The oracle for toggling a <c>&lt;details&gt;</c> on the live document, whatever path the document takes to do it: after <see cref="HtmlDocument.SetOpenAsync"/> the document must be
/// the document a fresh load of the toggled markup gives (page count and sizes, content extent, every text run, every element's bounds, the pixels of every page), and a toggle and its
/// reverse must leave the document as it was. The documents are chosen to exercise what a resumed layout can get wrong: page breaks decided by widows, orphans and keeps, flex, floats,
/// tables, columns, counters, footnotes, named pages, container queries and a table of contents that reads page numbers.
/// </summary>
public class DetailsToggleOracleTests
{
    private const string Lorem = "lorem ipsum dolor sit amet consectetur adipiscing elit sed do eiusmod tempor incididunt ut labore et dolore magna aliqua";

    private static string Paragraphs(string prefix, int count) => string.Concat(Enumerable.Range(0, count).Select(i => $"<p>{prefix}{i} {Lorem}</p>"));

    private static string Content(int count) => $"<p>inside text {Lorem} {Lorem}</p>" + string.Concat(Enumerable.Range(0, count).Select(i => $"<p>inner{i} {Lorem}</p>"));

    // Each case: a name for the report, the stylesheet, and the body with {OPEN} where a toggled details has (or lacks) its open attribute.
    public static IEnumerable<object[]> Cases()
    {
        const string Base = "body { font-size: 10pt } p { margin: 4pt 0 } summary { display: block; background: #ddd; padding: 2pt }";

        yield return Case("plain", Base, "{BEFORE}<details id=d {OPEN}><summary>S</summary>{CONTENT}</details>{AFTER}");
        yield return Case("widows-orphans-keeps", Base + " p { orphans: 3; widows: 3 } p:nth-child(7n) { break-after: avoid }", "{BEFORE}<details id=d {OPEN}><summary>S</summary>{CONTENT}</details>{AFTER}");
        yield return Case("break-inside-avoid", Base + " p { break-inside: avoid }", "{BEFORE}<details id=d {OPEN}><summary>S</summary>{CONTENT}</details>{AFTER}");
        yield return Case("flex-header", Base + " .hdr { display: flex } .hdr > div { flex: 1 }", "<div class=hdr><div>a</div><div>b</div></div>{BEFORE}<details id=d {OPEN}><summary>S</summary>{CONTENT}</details>{AFTER}");
        yield return Case("flex-after", Base + " .row { display: flex } .row > div { flex: 1 }", "{BEFORE}<details id=d {OPEN}><summary>S</summary>{CONTENT}</details><div class=row><div>a</div><div>b</div></div>{AFTER}");
        yield return Case("grid-after", Base + " .g { display: grid; grid-template-columns: 1fr 1fr }", "{BEFORE}<details id=d {OPEN}><summary>S</summary>{CONTENT}</details><div class=g><p>a</p><p>b</p></div>{AFTER}");
        yield return Case("floats", Base + " .f { float: right; width: 60pt }", "{BEFORE}<p class=f>float</p><details id=d {OPEN}><summary>S</summary>{CONTENT}</details>{AFTER}");
        yield return Case("table", Base + " td { border: 1pt solid }", "{BEFORE}<details id=d {OPEN}><summary>S</summary><table><tr><td>a</td><td>b</td></tr><tr><td>c</td><td>d</td></tr></table>{CONTENT}</details>{AFTER}");
        yield return Case("multicol", Base + " .cols { columns: 2 }", "<div class=cols>{BEFORE}<details id=d {OPEN}><summary>S</summary>{CONTENT}</details>{AFTER}</div>");
        yield return Case("counters", Base + " body { counter-reset: c } p::before { counter-increment: c; content: counter(c) '. ' }", "{BEFORE}<details id=d {OPEN}><summary>S</summary>{CONTENT}</details>{AFTER}");
        yield return Case("author-open-rules", Base + " details[open] { background: #cfc } details[open] > summary { font-weight: bold } details:not([open]) + p { color: #900 }", "{BEFORE}<details id=d {OPEN}><summary>S</summary>{CONTENT}</details><p>next</p>{AFTER}");
        yield return Case("sibling-combinators", Base + " details[open] ~ p { margin-left: 10pt } details + p { color: #900 }", "{BEFORE}<details id=d {OPEN}><summary>S</summary>{CONTENT}</details>{AFTER}");
        yield return Case("has-selector", Base + " body:has(details[open]) { background: #eef }", "{BEFORE}<details id=d {OPEN}><summary>S</summary>{CONTENT}</details>{AFTER}");
        yield return Case("container-query", Base + " .box { container-type: inline-size } @container (min-width: 100pt) { .box p { color: #006 } }", "<div class=box>{BEFORE}<details id=d {OPEN}><summary>S</summary>{CONTENT}</details>{AFTER}</div>");
        yield return Case("named-pages", Base + " @page wide { size: 400pt 200pt } .w { page: wide }", "{BEFORE}<details id=d {OPEN}><summary>S</summary>{CONTENT}</details><div class=w>{AFTER}</div>");
        yield return Case("footnotes", Base + " .fn { float: footnote }", "{BEFORE}<p>x<span class=fn>note one</span></p><details id=d {OPEN}><summary>S</summary><p>y<span class=fn>note two</span></p>{CONTENT}</details><p>z<span class=fn>note three</span></p>{AFTER}");
        yield return Case("target-counter-toc", Base + " a::after { content: ' ' target-counter(attr(href), page) }", "<p><a href='#end'>to the end</a></p>{BEFORE}<details id=d {OPEN}><summary>S</summary>{CONTENT}</details>{AFTER}<p id=end>the end</p>");
        yield return Case("two-details", Base, "{BEFORE}<details id=d {OPEN}><summary>S</summary>{CONTENT}</details><details><summary>other</summary><p>hidden</p></details>{AFTER}");
        yield return Case("nested-details", Base, "{BEFORE}<details id=d {OPEN}><summary>S</summary><details><summary>inner</summary><p>x</p></details>{CONTENT}</details>{AFTER}");
        yield return Case("generated-content", Base + " details::before { content: 'B'; display: block } details::after { content: 'A'; display: block }", "{BEFORE}<details id=d {OPEN}><summary>S</summary>{CONTENT}</details>{AFTER}");
    }

    private static object[] Case(string name, string css, string template) => [name, css, template];

    private static string Build(string template, string toggledOpenAttribute, int before = 6, int after = 14) =>
        template.Replace("{BEFORE}", Paragraphs("b", before)).Replace("{AFTER}", Paragraphs("a", after)).Replace("{CONTENT}", Content(12)).Replace("{OPEN}", toggledOpenAttribute);

    private static string Html(string css, string body) => TestDocument.Wrap(body, "<style>" + css + "</style>");

    private static HtmlDocumentOptions Paged() => new() { RecordTextRuns = true, EnableIncrementalUpdates = true, PageWidthPoints = 300, PageHeightPoints = 220 };

    private static HtmlDocumentOptions Screen() => new() { MediaType = MediaType.Screen, RecordTextRuns = true, EnableIncrementalUpdates = true, ViewportHeightPoints = 220 };

    private static async Task<(RasterRenderContext Context, HtmlDocument Document, RasterCanvas Measuring)> LoadAsync(string html, HtmlDocumentOptions options)
    {
        var (context, document) = await TestDocument.LoadAsync(html, options);
        return (context, document, context.CreateCanvas(1, 1));
    }

    // Everything a reader of the document can see of its layout, as numbers and pixels.
    private sealed record Snapshot(List<(double W, double H)> Pages, Size Extent, List<string> Runs, List<(int Page, double Baseline, double X, double Width)> Geometry, List<byte[]> Pixels, Rect? Bounds);

    private static async Task<Snapshot> SnapshotAsync(RasterRenderContext context, HtmlDocument document)
    {
        var pages = Enumerable.Range(0, document.Pages.Count).Select(i => (document.Pages[i].WidthPoints, document.Pages[i].HeightPoints)).ToList();
        var pixels = new List<byte[]>();
        for (var i = 0; i < document.Pages.Count; i++)
        {
            var canvas = await TestDocument.PaintAsync(context, document, i);
            pixels.Add(canvas.ToPixelBuffer().PremultipliedRgba.ToArray());
        }

        return new Snapshot(
            pages,
            document.ContentExtent,
            document.TextRuns.Select(r => r.Text).ToList(),
            document.TextRuns.Select(r => (r.PageIndex, r.Baseline, r.Bounds.X, r.Bounds.Width)).ToList(),
            pixels,
            document.GetElementBounds("d"));
    }

    // Where the first and last differing pixels of two pages are, for the failure message.
    private static string Where(byte[] a, byte[] b, double width)
    {
        var stride = (int)Math.Ceiling(width) * 4;
        int first = -1, last = -1, count = 0;
        for (var i = 0; i + 3 < Math.Min(a.Length, b.Length); i += 4)
        {
            if (a[i] != b[i] || a[i + 1] != b[i + 1] || a[i + 2] != b[i + 2] || a[i + 3] != b[i + 3])
            {
                if (first < 0) first = i;
                last = i;
                count++;
            }
        }

        return first < 0 ? $" (sizes {a.Length}/{b.Length})" : $" (expected {a[first]},{a[first + 1]},{a[first + 2]} found {b[first]},{b[first + 1]},{b[first + 2]}; {count} pixels, from x={first % stride / 4} y={first / stride} to x={last % stride / 4} y={last / stride})";
    }

    private static void AssertSame(string label, Snapshot expected, Snapshot actual)
    {
        Assert.True(expected.Pages.Count == actual.Pages.Count, $"{label}: {expected.Pages.Count} pages expected, {actual.Pages.Count} found");
        for (var i = 0; i < expected.Pages.Count; i++)
        {
            Assert.Equal(expected.Pages[i].W, actual.Pages[i].W, 3);
            Assert.Equal(expected.Pages[i].H, actual.Pages[i].H, 3);
        }

        Assert.Equal(expected.Extent, actual.Extent);
        Assert.Equal(expected.Runs, actual.Runs);
        for (var i = 0; i < expected.Geometry.Count; i++)
        {
            Assert.Equal(expected.Geometry[i].Page, actual.Geometry[i].Page);
            Assert.True(Math.Abs(expected.Geometry[i].Baseline - actual.Geometry[i].Baseline) < 0.01, $"{label}: run {i} ({expected.Runs[i]}) baseline {expected.Geometry[i].Baseline} vs {actual.Geometry[i].Baseline}");
            Assert.True(Math.Abs(expected.Geometry[i].X - actual.Geometry[i].X) < 0.01, $"{label}: run {i} x");
            Assert.True(Math.Abs(expected.Geometry[i].Width - actual.Geometry[i].Width) < 0.01, $"{label}: run {i} width");
        }

        Assert.Equal(expected.Bounds, actual.Bounds);
        for (var i = 0; i < expected.Pixels.Count; i++)
            Assert.True(expected.Pixels[i].AsSpan().SequenceEqual(actual.Pixels[i]), $"{label}: page {i} is painted differently{Where(expected.Pixels[i], actual.Pixels[i], expected.Pages[i].W)}");
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task OpeningADetails_LaysOutLikeAFreshLoadOfTheOpenMarkup_Paged(string name, string css, string template) => await OpenAndCompareAsync(name, css, template, Paged());

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task OpeningADetails_LaysOutLikeAFreshLoadOfTheOpenMarkup_Screen(string name, string css, string template) => await OpenAndCompareAsync(name, css, template, Screen());

    private static async Task OpenAndCompareAsync(string name, string css, string template, HtmlDocumentOptions options)
    {
        var (context, document, measuring) = await LoadAsync(Html(css, Build(template, string.Empty)), options);
        var (freshContext, fresh, _) = await LoadAsync(Html(css, Build(template, "open")), options);

        var result = await document.SetOpenAsync(document.GetElement("d")!, true, measuring);

        Assert.True(result.Applied, $"{name}: {result.Reason}");
        AssertSame(name + " open", await SnapshotAsync(freshContext, fresh), await SnapshotAsync(context, document));
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task ClosingADetails_LaysOutLikeAFreshLoadOfTheClosedMarkup_Paged(string name, string css, string template) => await CloseAndCompareAsync(name, css, template, Paged());

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task ClosingADetails_LaysOutLikeAFreshLoadOfTheClosedMarkup_Screen(string name, string css, string template) => await CloseAndCompareAsync(name, css, template, Screen());

    private static async Task CloseAndCompareAsync(string name, string css, string template, HtmlDocumentOptions options)
    {
        var (context, document, measuring) = await LoadAsync(Html(css, Build(template, "open")), options);
        var (freshContext, fresh, _) = await LoadAsync(Html(css, Build(template, string.Empty)), options);

        var result = await document.SetOpenAsync(document.GetElement("d")!, false, measuring);

        Assert.True(result.Applied, $"{name}: {result.Reason}");
        AssertSame(name + " close", await SnapshotAsync(freshContext, fresh), await SnapshotAsync(context, document));
    }

    // A case where opening changed nothing would pass every other test vacuously.
    [Theory]
    [MemberData(nameof(Cases))]
    public async Task EveryCaseIsOneWhereOpeningChangesWhatIsLaidOut(string name, string css, string template)
    {
        var (closedContext, closed, _) = await LoadAsync(Html(css, Build(template, string.Empty)), Paged());
        var (openContext, open, _) = await LoadAsync(Html(css, Build(template, "open")), Paged());

        var a = await SnapshotAsync(closedContext, closed);
        var b = await SnapshotAsync(openContext, open);

        Assert.False(a.Pages.Count == b.Pages.Count && a.Runs.SequenceEqual(b.Runs) && a.Pixels.Zip(b.Pixels).All(p => p.First.AsSpan().SequenceEqual(p.Second)), $"{name}: opening changes nothing");
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task AToggleAndItsReverse_LeaveTheDocumentAsItWas_Paged(string name, string css, string template) => await RoundTripAsync(name, css, template, Paged());

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task AToggleAndItsReverse_LeaveTheDocumentAsItWas_Screen(string name, string css, string template) => await RoundTripAsync(name, css, template, Screen());

    private static async Task RoundTripAsync(string name, string css, string template, HtmlDocumentOptions options)
    {
        var (context, document, measuring) = await LoadAsync(Html(css, Build(template, string.Empty)), options);
        var before = await SnapshotAsync(context, document);

        Assert.True((await document.SetOpenAsync(document.GetElement("d")!, true, measuring)).Applied, name);
        Assert.True((await document.SetOpenAsync(document.GetElement("d")!, false, measuring)).Applied, name);

        AssertSame(name + " round trip", before, await SnapshotAsync(context, document));
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task ListingAndPaintingTheDisclosures_LeaveTheDocumentAsItWas_Paged(string name, string css, string template) => await DisclosuresAsync(name, css, template, Paged(), "");

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task ListingAndPaintingTheOpenDisclosures_LeaveTheDocumentAsItWas_Paged(string name, string css, string template) => await DisclosuresAsync(name, css, template, Paged(), "open");

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task ListingAndPaintingTheDisclosures_LeaveTheDocumentAsItWas_Screen(string name, string css, string template) => await DisclosuresAsync(name, css, template, Screen(), "");

    // The runs a paint records are added to by each paint, so what is compared is the layout and what is drawn.
    private static void AssertUnchanged(string label, Snapshot expected, Snapshot actual) =>
        AssertSame(label, expected with { Runs = [], Geometry = [] }, actual with { Runs = [], Geometry = [] });

    // The disclosures are laid out in the other state of the live document and drawn from it; the document must be as it was, whichever way they are asked for.
    private static async Task DisclosuresAsync(string name, string css, string template, HtmlDocumentOptions options, string open)
    {
        var (context, document, measuring) = await LoadAsync(Html(css, Build(template, open)), options);
        var before = await SnapshotAsync(context, document);

        var visited = 0;
        var listed = await document.VisitDisclosuresAsync(measuring, async disclosure =>
        {
            visited++;
            await document.PaintDisclosureAsync(disclosure, context.CreateCanvas(300, 220));
            if (disclosure.InitiallyOpen)
                await document.PaintDisclosureHeadingAsync(disclosure, context.CreateCanvas(300, 220));
        });

        Assert.Equal(listed.Count, visited);
        AssertUnchanged(name + " visited", before, await SnapshotAsync(context, document));

        // Drawn one by one afterwards, each putting the document in its state and back; and listed again from the listing the document has.
        foreach (var disclosure in listed)
            await document.PaintDisclosureAsync(disclosure, context.CreateCanvas(300, 220));

        Assert.Equal(listed.Count, (await document.GetDisclosuresAsync(measuring)).Count);
        await document.VisitDisclosuresAsync(measuring, disclosure => document.PaintDisclosureAsync(disclosure, context.CreateCanvas(300, 220)));
        AssertUnchanged(name + " painted", before, await SnapshotAsync(context, document));
    }
}
