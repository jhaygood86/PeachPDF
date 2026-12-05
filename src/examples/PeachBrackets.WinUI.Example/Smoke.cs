using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using PeachDrawing.Core;
using System.Text;

namespace PeachBrackets.WinUI.Example;

internal static class Smoke
{
    public static void Run(HtmlView view, string resultPath, Application app)
    {
        var report = new StringBuilder();
        var done = false;

        void Finish(string status)
        {
            if (done)
                return;

            done = true;
            report.Insert(0, status + "\n");
            File.WriteAllText(resultPath, report.ToString());
            app.Exit();
            Environment.Exit(status == "OK" ? 0 : 1);
        }

        view.DocumentFailed += (_, e) => Finish("FAILED: " + e.Exception);
        view.DocumentLoaded += async (_, _) =>
        {
            try
            {
                var document = view.Document!;
                report.AppendLine($"pages={document.Pages.Count}");

                // Give the first paint a moment, then ask the document what it says about a few points.
                await Task.Delay(500);
                var link = document.GetElementBounds("link")!.Value;
                var card = document.GetElementBounds("card")!.Value;
                var locked = document.GetElementBounds("locked")!.Value;
                var pinned = document.GetElementBounds("pinned")!.Value;
                report.AppendLine($"link-cursor={document.GetCursorAt(0, link.X + 2, link.Y + 2).Shape}");
                report.AppendLine($"card-cursor={document.GetCursorAt(0, card.X + 2, card.Y + 2).Shape}");
                report.AppendLine($"locked-selectable={document.GetInteractionAt(0, locked.X + 2, locked.Y + 2).CanSelectText}");
                report.AppendLine($"pinned-touch={document.GetInteractionAt(0, pinned.X + 2, pinned.Y + 2).TouchActions}");
                report.AppendLine($"hint-hover-media={document.TextRuns.Any(r => r.Text.Contains("hover capable"))}");

                // Hover the card: the :hover rule grows it, which moves what is below.
                var before = document.GetElementBounds("locked")!.Value.Y;
                using var measuring = new PeachDrawing.Win2D.Win2dComposer(new PeachDrawing.Win2D.Win2dRenderContext(Microsoft.Graphics.Canvas.CanvasDevice.GetSharedDevice()), 1, 1);
                var result = await document.SetPointerStateAsync(0, card.X + 2, card.Y + 2, false, measuring.Canvas);
                var after = document.GetElementBounds("locked")!.Value.Y;
                report.AppendLine($"hover-applied={result.Applied} moved={after - before:0.#}");

                Finish("OK");
            }
            catch (Exception e)
            {
                Finish("FAILED: " + e);
            }
        };

        // A document that never loads must not hang the run.
        var timer = view.DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromSeconds(30);
        timer.Tick += (_, _) => Finish("FAILED: timed out");
        timer.Start();
    }

    /// <summary>
    /// Loads one web page (<c>--web &lt;result&gt; &lt;address&gt; [--scripting]</c>) the way the demo's web showcases do, with or without the page's own scripts, and
    /// writes what the control makes of it to the result file and a picture of its top to <c>&lt;result&gt;.png</c>. The scripts' own log is <c>scripts.log</c>.
    /// </summary>
    public static async void RunWeb(Window window, string resultPath, string address, bool scripting, Application app)
    {
        var report = new StringBuilder();
        var status = "OK";
        try
        {
            var host = new Microsoft.UI.Xaml.Controls.Grid { Width = 1200, Height = 900 };
            window.Content = host;
            var view = new HtmlView { Input = PeachBrackets.InputCapabilities.Mouse, AllowNetworkAccess = true, DocumentBaseUri = new Uri(address) };
            if (scripting)
            {
                var scriptOptions = new PeachBrackets.Scripting.JintScriptOptions
                {
                    Logger = new ScriptLog(),
                    ScriptTimeout = TimeSpan.FromSeconds(10),
                    MaxVirtualTime = TimeSpan.FromSeconds(30),
                    MaxCallbacks = 50_000,
                };

                // A script of the developer's own, run before the page's (PEACH_USER_SCRIPT=<file>): what to count, or what to leave out.
                if (Environment.GetEnvironmentVariable("PEACH_USER_SCRIPT") is { Length: > 0 } userScript)
                    scriptOptions.UserScripts.Add(new PeachBrackets.Scripting.UserScript(userScript, File.ReadAllText(userScript)));

                view.ScriptHost = new PeachBrackets.Scripting.JintScriptHost(scriptOptions);
                if (Environment.GetEnvironmentVariable("PEACH_HTTP_NETWORK") == "1")
                    view.ScriptNetwork = new HttpScriptNetwork();
                ScriptLog.Begin(address);
            }

            host.Children.Add(view);
            var finished = new TaskCompletionSource<string?>();
            view.DocumentLoaded += (_, _) => finished.TrySetResult(null);
            view.DocumentFailed += (_, e) => finished.TrySetResult(e.Exception.ToString());

            var fetch = System.Diagnostics.Stopwatch.StartNew();
            using var client = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", PeachBrackets.HostResourceLoader.UserAgent);
            var source = await client.GetStringAsync(address);
            report.AppendLine($"fetched {source.Length} chars in {fetch.ElapsedMilliseconds} ms");

            var classes = !scripting && address.Contains("arstechnica") ? WebPageTraits.RootClasses("web_arstechnica", false) : [];
            view.Html = await Task.Run(() => PageRewriter.Rewrite(source, address, classes, scripting));

            var load = System.Diagnostics.Stopwatch.StartNew();
            var winner = await Task.WhenAny(finished.Task, Task.Delay(180000));
            var error = winner == finished.Task ? await finished.Task : "timed out";
            report.AppendLine($"loaded in {load.ElapsedMilliseconds} ms");

            // What the page leaves in memory: the managed heap after a full collection, and the most the process held at once.
            var peak = System.Diagnostics.Process.GetCurrentProcess().PeakWorkingSet64;
            GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
            report.AppendLine($"memory: managed heap {GC.GetTotalMemory(true) / (1024 * 1024)} MB after a full collection, peak working set {peak / (1024 * 1024)} MB");

            // PEACH_HOLD_SECONDS keeps the page loaded for that long, for a dump of the heap to be taken of it.
            if (int.TryParse(Environment.GetEnvironmentVariable("PEACH_HOLD_SECONDS"), out var holdSeconds) && holdSeconds > 0)
                await Task.Delay(holdSeconds * 1000);
            if (error is not null)
                throw new InvalidOperationException(error);

            var document = view.Document!;
            await Task.Delay(1000);
            report.AppendLine($"pages={document.Pages.Count} contentHeight={document.GetContentHeight(0):0}pt textRuns={document.TextRuns.Count}");
            report.AppendLine("text: " + string.Concat(document.TextRuns.Take(60).Select(r => r.Text + " ")).ReplaceLineEndings(" "));

            // The page's iframes and what each shows (an ad slot that stays empty is a frame that loaded nothing, or one whose document has no text).
            report.AppendLine($"frames={CountFrames(document.Frames)}");
            DumpFrames(report, document.Frames, 1);

            var page = document.Pages[0];
            var height = Math.Min(document.GetContentHeight(0), 1100);
            using var composer = new PeachDrawing.Win2D.Win2dComposer(new PeachDrawing.Win2D.Win2dRenderContext(Microsoft.Graphics.Canvas.CanvasDevice.GetSharedDevice()), page.WidthPoints, height);
            await document.PaintPageRegionAsync(0, composer.Canvas, new Rect(0, 0, page.WidthPoints, height));
            await using var png = File.Create(resultPath + ".png");
            await composer.SaveAsync(png);
        }
        catch (Exception e)
        {
            status = "FAILED: " + e;
        }

        File.WriteAllText(resultPath, status + Environment.NewLine + report);
        app.Exit();
        Environment.Exit(status == "OK" ? 0 : 1);
    }

    private static int CountFrames(IReadOnlyList<PeachBrackets.DocumentFrame> frames) => frames.Sum(f => 1 + CountFrames(f.Children));

    private static void DumpFrames(StringBuilder report, IReadOnlyList<PeachBrackets.DocumentFrame> frames, int depth)
    {
        foreach (var frame in frames)
        {
            var address = frame.Address is { Length: > 100 } long_ ? long_[..100] + "..." : frame.Address;
            report.AppendLine($"{new string(' ', depth * 2)}frame {frame.Source} {frame.WidthPoints:0}x{frame.HeightPoints:0}pt loaded={frame.Loaded} textRuns={frame.TextRuns} {address}");
            DumpFrames(report, frame.Children, depth + 1);
        }
    }

    /// <summary>Loads every showcase of the demo in a view and reports the ones that fail, and checks the screen-only ones for what they exist to show.</summary>
    public static async void RunAll(Window window, string resultPath, Application app)
    {
        var report = new StringBuilder();
        var failures = 0;
        try
        {
            var showcases = ShowcaseCatalog.Load();
            report.AppendLine($"showcases={showcases.Count}");
            var host = new Microsoft.UI.Xaml.Controls.Grid { Width = 800, Height = 600 };
            window.Content = host;

            foreach (var showcase in showcases)
            {
                var view = new HtmlView { Input = PeachBrackets.InputCapabilities.Mouse };
                host.Children.Clear();
                host.Children.Add(view);

                var finished = new TaskCompletionSource<string?>();
                view.DocumentLoaded += (_, _) => finished.TrySetResult(null);
                view.DocumentFailed += (_, e) => finished.TrySetResult(e.Exception.Message);
                view.Html = File.ReadAllText(showcase.Path);

                var winner = await Task.WhenAny(finished.Task, Task.Delay(30000));
                var error = winner == finished.Task ? await finished.Task : "timed out";
                error ??= Check(showcase, view);

                if (error is not null)
                {
                    failures++;
                    report.AppendLine($"FAIL {showcase.Slug}: {error}");
                }
            }

            report.AppendLine($"failures={failures}");
        }
        catch (Exception e)
        {
            failures++;
            report.AppendLine("FAILED: " + e);
        }

        File.WriteAllText(resultPath, (failures == 0 ? "OK" : "FAILED") + Environment.NewLine + report);
        app.Exit();
        Environment.Exit(failures == 0 ? 0 : 1);
    }

    // What a showcase has to be true of once it is loaded: it is one surface (screen media has no pages), and the screen-only ones show their feature.
    private static string? Check(Showcase showcase, HtmlView view)
    {
        var document = view.Document!;
        if (document.Pages.Count != 1)
            return $"{document.Pages.Count} pages";

        switch (showcase.Slug)
        {
            case "screen_long_page" when document.GetContentHeight(0) < 14000:
                return $"content height {document.GetContentHeight(0):0}pt is not beyond a 14000pt page";

            case "screen_sticky_header" or "screen_fixed_toolbar":
            {
                var word = showcase.Slug == "screen_sticky_header" ? "Sticky page header" : "Fixed toolbar";
                var before = document.TextRuns.FirstOrDefault(r => r.Text.Contains(word))?.Bounds.Y;
                document.SetViewport(new Rect(0, 400, 800, 600));
                var after = document.TextRuns.FirstOrDefault(r => r.Text.Contains(word))?.Bounds.Y;
                if (before is null || after is null || Math.Abs(after.Value - before.Value - 400) > 2)
                    return $"{word} did not follow the viewport ({before} -> {after})";
                break;
            }
        }

        return null;
    }
}
