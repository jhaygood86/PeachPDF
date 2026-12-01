using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using PeachBrackets.Engine.Tests.TestSupport;
using PeachBrackets.Html.Dom;
using PeachBrackets.Html.Utils;
using Xunit;

namespace PeachBrackets.Engine.Tests.Html.Core.Parse;

/// <summary>
/// A safety net for changes to how styles are made: a text of every box of a laid-out document (what each is, every computed property it holds, where it is), hashed.
/// The corpus tool writes one hash per document of a directory (the harness's <c>--html-only</c> export of the showcases) to a file, so a change that must not move any
/// box can be compared against the file a build before it wrote: <c>PEACH_STYLE_CORPUS=&lt;dir&gt; PEACH_STYLE_OUT=&lt;file&gt;</c> and run this class.
/// </summary>
public class BoxStyleCorpusTests
{
    internal static string Dump(CssBox root)
    {
        var text = new StringBuilder();

        // Resolving a highlight makes a throwaway box under the element, so every one is resolved before the walk over the boxes begins.
        foreach (var box in LayoutHarness.Descendants(root).ToList())
        {
            if (box.HtmlTag is not null && box.HtmlContainer is { CssData: { HasSelectionRules: true } } container)
            {
                PeachBrackets.Html.Parse.DomParser.ResolveHighlightStyle(container, box, "selection");
                PeachBrackets.Html.Parse.DomParser.ResolveHighlightStyle(container, box, "highlight(mark)");
            }
        }

        Walk(root, 0, text);
        return text.ToString();
    }

    private static void Walk(CssBox box, int depth, StringBuilder text)
    {
        text.Append(' ', depth).Append(box.GetType().Name).Append(' ').Append(box.HtmlTag?.Name ?? "-");
        if (box.IsBeforePseudoElement) text.Append(" ::before");
        if (box.IsAfterPseudoElement) text.Append(" ::after");
        if (box.IsMarkerPseudoElement) text.Append(" ::marker");
        if (box.IsFirstLetterPseudoElement) text.Append(" ::first-letter");
        text.Append(" display=").Append(box.Display).Append('/').Append(box.ComputedDisplay)
            .Append(" position=").Append(box.Position).Append('/').Append(box.ComputedPosition)
            .Append(" float=").Append(box.Float).Append('/').Append(box.ComputedFloat);
        if (box.Text is { Length: > 0 } own)
            text.Append(" text=").Append(own.Length);
        text.Append(" at=").Append(box.Location.X.ToString("0.###", CultureInfo.InvariantCulture)).Append(',').Append(box.Location.Y.ToString("0.###", CultureInfo.InvariantCulture))
            .Append(" to=").Append(box.ActualRight.ToString("0.###", CultureInfo.InvariantCulture)).Append(',').Append(box.ActualBottom.ToString("0.###", CultureInfo.InvariantCulture)).AppendLine();

        foreach (var (name, value) in CssUtils.SnapshotProperties(box).OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            if (value is not null)
                text.Append(' ', depth + 1).Append(name).Append(": ").Append(value).AppendLine();
        }

        if (CssUtils.SnapshotCustomProperties(box) is { } custom)
        {
            foreach (var (name, value) in custom.OrderBy(pair => pair.Key, StringComparer.Ordinal))
                text.Append(' ', depth + 1).Append("--").Append(name).Append(": ").Append(value).AppendLine();
        }

        // The styles of the pseudo-elements that have no box of their own, which the layout and the painter read off a box: what the cascade resolved (first-line, placeholder), and what a painter would ask for (selection, a highlight).
        AppendStyle(text, depth, "::first-line", box.ResolvedFirstLineStyle);
        AppendStyle(text, depth, "::first-line (inline)", box.FirstLineInlineStyle);
        AppendStyle(text, depth, "::placeholder", box.ResolvedPlaceholderStyle);
        if (box.HtmlTag is not null && box.HtmlContainer is { CssData: { HasSelectionRules: true } } container)
        {
            AppendStyle(text, depth, "::selection", PeachBrackets.Html.Parse.DomParser.ResolveHighlightStyle(container, box, "selection"));
            AppendStyle(text, depth, "::highlight(mark)", PeachBrackets.Html.Parse.DomParser.ResolveHighlightStyle(container, box, "highlight(mark)"));
        }

        foreach (var child in box.Boxes)
            Walk(child, depth + 1, text);
    }

    private static void AppendStyle(StringBuilder text, int depth, string label, CssBox? style)
    {
        if (style is null)
            return;

        text.Append(' ', depth + 1).Append(label).Append(" of ").Append(style.ParentBox?.HtmlTag?.Name ?? "-").AppendLine();
        foreach (var (name, value) in CssUtils.SnapshotProperties(style).OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            if (value is not null)
                text.Append(' ', depth + 2).Append(name).Append(": ").Append(value).AppendLine();
        }
    }

    private static string HashOf(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16];

    [Fact]
    public async Task ADumpOfTheSameDocumentIsTheSameTwice()
    {
        const string html = "<html><body style='margin:0'><style>p::before{content:'x'} .f{display:flex}</style><div class=f><p>one</p><span style='position:absolute'>two</span></div></body></html>";
        var (first, _) = await LayoutHarness.LayoutAsync(html);
        var (second, _) = await LayoutHarness.LayoutAsync(html);

        Assert.Equal(Dump(first), Dump(second));
        Assert.Contains("::before", Dump(first));
    }

    [Fact]
    public async Task DumpTheCorpus()
    {
        var directory = Environment.GetEnvironmentVariable("PEACH_STYLE_CORPUS");
        var output = Environment.GetEnvironmentVariable("PEACH_STYLE_OUT");
        if (string.IsNullOrEmpty(directory) || string.IsNullOrEmpty(output))
            return;

        var lines = new List<string>();
        foreach (var file in Directory.GetFiles(directory, "*.html").OrderBy(f => f, StringComparer.Ordinal))
        {
            string line;
            try
            {
                // With PEACH_STYLE_VERIFY set every style the cascade shares is compared with the one it would have made (a difference throws).
                var check = Environment.GetEnvironmentVariable("PEACH_STYLE_VERIFY") is { Length: > 0 } ? new PeachBrackets.Html.Parse.DomParser.SharedStyleCheck() : null;
                PeachBrackets.Html.Parse.DomParser.VerifySharedStyles.Value = check;
                var (root, _) = await LayoutHarness.LayoutAsync(await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken));
                line = HashOf(Dump(root));
            }
            catch (Exception exception)
            {
                line = "error " + exception.GetType().Name;
            }

            PeachBrackets.Html.Parse.DomParser.VerifySharedStyles.Value = null;
            lines.Add(Path.GetFileName(file) + "\t" + line);
        }

        await File.WriteAllLinesAsync(output, lines, TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// With <c>PEACH_STYLE_REPLAY=&lt;file&gt;</c> and the corpus: for every box that is the first of an element, gives it back the style its element computed to, runs what the cascade does after
    /// that point again (<c>FinishStyle</c>, logical properties) and writes the properties that then differ from the style the load left, with a count and the first tags: what the load changes
    /// that is not a function of the element's style.
    /// </summary>
    [Fact]
    public async Task ReplayTheCorpus()
    {
        var directory = Environment.GetEnvironmentVariable("PEACH_STYLE_CORPUS");
        var output = Environment.GetEnvironmentVariable("PEACH_STYLE_REPLAY");
        if (string.IsNullOrEmpty(directory) || string.IsNullOrEmpty(output))
            return;

        var counts = new SortedDictionary<string, (int Count, HashSet<string> Tags, string Example)>(StringComparer.Ordinal);
        var boxesChecked = 0;
        foreach (var file in Directory.GetFiles(directory, "*.html").OrderBy(f => f, StringComparer.Ordinal))
        {
            try
            {
                var (root, container) = await LayoutHarness.LayoutAsync(await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken));
                var parser = new PeachBrackets.Html.Parse.CssValueParser(container.RenderContext);
                var all = new List<CssBox>();
                Collect(root, all);
                foreach (var box in all)
                {
                    if (box.HtmlTag?.Node is not { CascadedStyle: { } cascaded } element || !ReferenceEquals(element.PrimaryBox, box) || box.IsPseudoElement || box.IsDisplayContentsShell)
                        continue;

                    boxesChecked++;
                    var own = box.ComputedStyle;
                    var before = CssUtils.SnapshotProperties(box);
                    box.AdoptComputedStyle(cascaded);
                    try
                    {
                        PeachBrackets.Html.Parse.DomParser.FinishStyle(parser, box, []);
                        box.ResolveLogicalProperties();
                        var after = CssUtils.SnapshotProperties(box);
                        foreach (var (name, value) in before)
                        {
                            if (after.TryGetValue(name, out var replayed) && replayed == value)
                                continue;

                            counts.TryGetValue(name, out var entry);
                            entry.Tags ??= [];
                            entry.Tags.Add(box.HtmlTag.Name);
                            counts[name] = (entry.Count + 1, entry.Tags, entry.Example ?? Path.GetFileName(file) + " <" + box.HtmlTag.Name + "> was '" + value + "' replayed '" + replayed + "'");
                        }
                    }
                    finally
                    {
                        box.AdoptComputedStyle(own);
                    }
                }
            }
            catch (Exception exception)
            {
                counts["(error " + exception.GetType().Name + " in " + Path.GetFileName(file) + ")"] = (1, [], exception.Message);
            }
        }

        var lines = new List<string> { "boxes replayed: " + boxesChecked };
        foreach (var (name, entry) in counts)
            lines.Add(name + "	" + entry.Count + "	" + string.Join(',', entry.Tags.Take(8)) + "	" + entry.Example);
        await File.WriteAllLinesAsync(output, lines, TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// With <c>PEACH_STYLE_STORED=&lt;file&gt;</c> and the corpus: cascades every document again under the state it was last cascaded under and writes the boxes whose stored cascade result
    /// (<c>CssBox.CascadeResult</c>, what a restyle takes as its baseline) is not what that gives, or that have none.
    /// </summary>
    [Fact]
    public async Task TheStoredCascadeResultsAreWhatCascadingAgainGivesOverTheCorpus()
    {
        var directory = Environment.GetEnvironmentVariable("PEACH_STYLE_CORPUS");
        var output = Environment.GetEnvironmentVariable("PEACH_STYLE_STORED");
        if (string.IsNullOrEmpty(directory) || string.IsNullOrEmpty(output))
            return;

        var lines = new List<string>();
        foreach (var file in Directory.GetFiles(directory, "*.html").OrderBy(f => f, StringComparer.Ordinal))
        {
            try
            {
                var (root, container) = await LayoutHarness.LayoutAsync(await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken));
                var all = new List<CssBox>();
                Collect(root, all);
                var stored = new Dictionary<CssBox, (PeachBrackets.Html.Dom.ComputedStyle? Style, string Snapshot)>();
                foreach (var box in all)
                    stored[box] = (box.CascadeResult, box.CascadeResult is null ? "" : Describe(box, box.CascadeResult));

                var bad = 0;
                var missing = 0;
                var example = "";
                PeachBrackets.Html.Parse.DomParser.RecascadeForState(container, root);
                foreach (var box in all)
                {
                    if (box.IsPseudoElement && box.HtmlTag is not null)
                        continue;

                    var (style, snapshot) = stored[box];
                    if (style is null)
                    {
                        missing++;
                        var kind = box.GetType().Name + '/' + (box.HtmlTag?.Name ?? (box.IsPseudoElement ? "::pseudo" : box.Text is { Length: > 0 } ? "text" : "anon")) + (box.ParentBox is null ? "/root" : "");
                        example = example.Contains(kind) ? example : example + kind + ' ';
                        continue;
                    }

                    if (Describe(box, box.CascadeResult!) != snapshot)
                    {
                        bad++;
                        example = example.Length == 0 ? (box.HtmlTag?.Name ?? (box.IsPseudoElement ? "::pseudo" : "#box")) : example;
                    }
                }

                if (bad > 0 || missing > 0)
                    lines.Add(Path.GetFileName(file) + "	differ " + bad + "	none " + missing + "	" + example);
            }
            catch (Exception exception)
            {
                lines.Add(Path.GetFileName(file) + "	error " + exception.GetType().Name + ": " + exception.Message);
            }
        }

        await File.WriteAllLinesAsync(output, lines, TestContext.Current.CancellationToken);
    }

    private static string Describe(CssBox box, PeachBrackets.Html.Dom.ComputedStyle style)
    {
        var own = box.ComputedStyle;
        box.AdoptComputedStyle(style);
        try
        {
            return string.Join(';', CssUtils.SnapshotProperties(box).OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Key + '=' + p.Value));
        }
        finally
        {
            box.AdoptComputedStyle(own);
        }
    }

    /// <summary>
    /// With <c>PEACH_CASCADE_BENCH=&lt;file&gt;</c>: times parsing and cascading (not layout) of a generated page of several thousand styled elements, and writes the median and the best of seven runs in milliseconds. A relative figure for
    /// changes to how styles are made: run it before and after on the same machine in the same configuration.
    /// </summary>
    [Fact]
    public async Task TimeTheCascade()
    {
        var output = Environment.GetEnvironmentVariable("PEACH_CASCADE_BENCH");
        if (string.IsNullOrEmpty(output))
            return;

        var html = new StringBuilder("<html><head><style>");
        for (var rule = 0; rule < 40; rule++)
            html.Append(".c").Append(rule).Append(" { color: rgb(").Append(rule * 5).Append(",10,20); margin: ").Append(rule % 7).Append("px; padding: 2px; font-size: ").Append(10 + (rule % 5)).Append("px } .c").Append(rule).Append(":hover > span { background: rgb(1,2,3) } ");
        html.Append("ul > li:nth-child(odd) { background: rgb(240,240,240) } table td { border: 1px solid rgb(0,0,0) } p::before { content: '*' }</style></head><body>");
        for (var block = 0; block < 300; block++)
        {
            html.Append("<div class='c").Append(block % 40).Append("'><p>text <span>a</span> <b>b</b></p><ul><li>1</li><li>2</li><li>3</li></ul><table><tr><td>x</td><td>y</td></tr></table></div>");
        }

        html.Append("</body></html>");
        var text = html.ToString();
        var times = new List<double>();
        for (var run = 0; run < 8; run++)
        {
            var context = new PeachPDF.Rendering.HtmlRenderContext();
            var container = new PeachBrackets.Html.HtmlContainerInt(context);
            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            await container.SetHtml(text, null);
            var elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            if (run > 0)
                times.Add(elapsed);
        }

        times.Sort();
        await File.WriteAllTextAsync(output, "median " + times[times.Count / 2].ToString("0.0", CultureInfo.InvariantCulture) + " ms, best " + times[0].ToString("0.0", CultureInfo.InvariantCulture) + " ms", TestContext.Current.CancellationToken);
    }

    private static void Collect(CssBox box, List<CssBox> into)
    {
        into.Add(box);
        foreach (var child in box.Boxes)
            Collect(child, into);
    }
}
