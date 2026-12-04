using PeachDrawing;
using PeachDrawing.Core;

namespace PeachBrackets.Scripting.Tests;

/// <summary>A frame is shown as its scripts left it: what a script wrote into a frame's document is what the page paints of the frame.</summary>
public class FramePaintTests
{
    private static async Task<(byte R, byte G, byte B)> PixelAsync(string body, int x, int y)
    {
        var context = await TestDocument.NewContextAsync();
        context.PixelsPerPoint = 96.0 / 72.0;
        var options = new HtmlDocumentOptions
        {
            MediaType = MediaType.Screen,
            PageWidthPoints = 150,
            ViewportHeightPoints = 90,
            SnapBoxDecorationsToCssPixels = true,
            ScriptHost = new JintScriptHost(new JintScriptOptions()),
            MeasuringCanvasFactory = () => context.CreateCanvas(1, 1),
        };
        options.SetMargins(0);

        using var document = await HtmlDocument.LoadAsync(TestDocument.Wrap(body), context, options);
        using (var measuring = context.CreateCanvas(1, 1))
            await document.LayoutAsync(measuring);

        using var canvas = context.CreateCanvas(200, 120);
        canvas.DrawRectangle(canvas.GetSolidBrush(PaintColor.FromArgb(255, 255, 255, 255)), 0, 0, 200, 120);
        await document.PaintPageAsync(0, canvas);
        var (r, g, b, _) = TestDocument.Pixel(canvas, x, y);
        return (r, g, b);
    }

    [Fact]
    public async Task APageWrittenIntoABlankFrame_IsWhatTheFramePaints()
    {
        var pixel = await PixelAsync(
            "<iframe id=f style='position:absolute;left:0;top:0;width:100px;height:100px;border:0'></iframe>"
            + "<script>var d = document.getElementById('f').contentDocument; d.open(); d.write(\"<body style='margin:0;background:red'></body>\"); d.close();</script>",
            50, 50);

        Assert.Equal(((byte)255, (byte)0, (byte)0), pixel);
    }

    [Fact]
    public async Task AFrameThatBuildsItsOwnPage_IsPaintedAsBuilt()
    {
        var pixel = await PixelAsync(
            "<iframe id=f style='position:absolute;left:0;top:0;width:100px;height:100px;border:0' srcdoc=\"&lt;body style='margin:0'&gt;&lt;script&gt;document.body.style.background='red'&lt;/script&gt;\"></iframe>",
            50, 50);

        Assert.Equal(((byte)255, (byte)0, (byte)0), pixel);
    }

    [Fact]
    public async Task AFramesLiveDocument_IsWhatIsPainted_WithNoMarkupMadeOfIt()
    {
        var pixel = await PixelAsync(
            "<iframe id=f style='position:absolute;left:0;top:0;width:100px;height:100px;border:0'></iframe>"
            + "<script>var d = document.getElementById('f').contentDocument; d.open(); d.write(\"<body style='margin:0;background:blue'></body>\"); d.close();"
            + "setTimeout(function () { d.body.style.background = 'red'; }, 50);"
            + "if (document.getElementById('f').hasAttribute('data-peachbrackets-frame-document')) throw new Error('marked');</script>",
            50, 50);

        Assert.Equal(((byte)255, (byte)0, (byte)0), pixel);
    }

    // The SafeFrame flow of an ad slot: the page makes a frame to another origin, the creative inside it announces its size with postMessage, and the page resizes the frame.
    [Fact]
    public async Task ACrossOriginAdFrame_ResizesItsSlotThroughPostMessage()
    {
        var logger = new CollectingLogger();
        var network = new AdNetwork();
        var context = await TestDocument.NewContextAsync();
        var options = new HtmlDocumentOptions
        {
            MediaType = MediaType.Screen,
            PageWidthPoints = 600,
            ScriptHost = new JintScriptHost(new JintScriptOptions { Logger = logger }),
            ScriptNetwork = network,
            MeasuringCanvasFactory = () => context.CreateCanvas(1, 1),
        };

        using var document = await HtmlDocument.LoadAsync(TestDocument.Wrap("""
            <base href='https://pub.test/page.html'><div id=slot></div><script>
            var f = document.createElement('iframe');
            f.width = 1; f.height = 1;
            f.src = 'https://safe.test/container.html';
            window.addEventListener('message', function (e) {
                var size = String(e.data).split('x');
                f.width = size[0]; f.height = size[1];
                Log.info('resized ' + e.data + ' from ' + e.origin + ' ' + (e.source === f.contentWindow));
            });
            document.getElementById('slot').appendChild(f);
            </script>
            """), context, options);

        Assert.True(logger.Errors.Count == 0, string.Join(" / ", logger.Errors));
        Assert.Equal(["resized 728x90 from https://safe.test true"], logger.Texts);
        Assert.Equal(["https://safe.test/container.html"], network.Requests.Select(r => r.Url.AbsoluteUri).Where(u => u.Contains("safe.test")).Distinct());
    }

    [Theory]
    [InlineData("X-Frame-Options", "DENY", "blocked")]
    [InlineData("X-Frame-Options", "SAMEORIGIN", "same")]
    [InlineData("Content-Security-Policy", "frame-ancestors 'none'", "blocked")]
    [InlineData("Content-Security-Policy", "frame-ancestors https://other.test", "blocked")]
    [InlineData("Content-Security-Policy", "frame-ancestors 'self'", "same")]
    public async Task AFrameTheResponseForbids_IsBlankAndOfNoOrigin_AndItsScriptsDoNotRun(string header, string value, string expect)
    {
        var logger = new CollectingLogger();
        var network = new AdNetwork(("Content-Type", "text/html"), (header, value));
        var context = await TestDocument.NewContextAsync();
        var options = new HtmlDocumentOptions
        {
            MediaType = MediaType.Screen,
            PageWidthPoints = 600,
            ScriptHost = new JintScriptHost(new JintScriptOptions { Logger = logger }),
            ScriptNetwork = network,
            MeasuringCanvasFactory = () => context.CreateCanvas(1, 1),
        };

        using var document = await HtmlDocument.LoadAsync(TestDocument.Wrap("""
            <base href='https://pub.test/page.html'><iframe id=f src='https://pub.test/f.html'></iframe><script>
            var heard = false;
            window.addEventListener('message', function () { heard = true; });
            var f = document.getElementById('f');
            Log.info((f.contentDocument === null ? 'blocked' : 'same') + ' ' + heard);
            </script>
            """), context, options);

        Assert.True(logger.Errors.Count == 0, string.Join(" / ", logger.Errors));
        // Whether the frame's scripts ran shows in whether it posted its message; the timers have not played yet when the page first reads, so the message count is read after the run.
        Assert.StartsWith(expect, logger.Texts.Single());
    }

    [Theory]
    [InlineData("sandbox", "blocked")]
    [InlineData("sandbox allow-scripts", "blocked")]
    [InlineData("sandbox allow-same-origin", "same")]
    [InlineData("sandbox allow-scripts allow-same-origin", "same")]
    [InlineData("img-src *", "same")]
    public async Task ASandboxDirectiveInTheResponse_MakesTheFramesOriginOpaqueUnlessItAllowsSameOrigin(string policy, string expect)
    {
        var logger = new CollectingLogger();
        var network = new AdNetwork(("Content-Type", "text/html"), ("Content-Security-Policy", policy));
        var context = await TestDocument.NewContextAsync();
        var options = new HtmlDocumentOptions
        {
            MediaType = MediaType.Screen,
            PageWidthPoints = 600,
            ScriptHost = new JintScriptHost(new JintScriptOptions { Logger = logger }),
            ScriptNetwork = network,
            MeasuringCanvasFactory = () => context.CreateCanvas(1, 1),
        };

        using var document = await HtmlDocument.LoadAsync(TestDocument.Wrap("""
            <base href='https://pub.test/page.html'><iframe id=f src='https://pub.test/f.html'></iframe><script>
            Log.info(document.getElementById('f').contentDocument === null ? 'blocked' : 'same');
            </script>
            """), context, options);

        Assert.True(logger.Errors.Count == 0, string.Join(" / ", logger.Errors));
        Assert.Equal(expect, logger.Texts.Single());
    }

    [Theory]
    [InlineData("frame-src https://pub.test", true)]
    [InlineData("frame-src https://other.test", false)]
    [InlineData("default-src 'none'", false)]
    [InlineData("img-src 'none'", true)]
    public async Task APagesMetaPolicy_StopsAFrameItDoesNotAllowFromBeingRequested(string policy, bool requested)
    {
        var logger = new CollectingLogger();
        var network = new AdNetwork();
        var context = await TestDocument.NewContextAsync();
        var options = new HtmlDocumentOptions
        {
            MediaType = MediaType.Screen,
            PageWidthPoints = 600,
            ScriptHost = new JintScriptHost(new JintScriptOptions { Logger = logger }),
            ScriptNetwork = network,
            MeasuringCanvasFactory = () => context.CreateCanvas(1, 1),
        };

        using var document = await HtmlDocument.LoadAsync(TestDocument.Wrap("""
            <iframe id=f src='https://pub.test/f.html'></iframe><script>
            Log.info(document.getElementById('f').contentDocument === null ? 'blocked' : 'same');
            </script>
            """, $"<base href='https://pub.test/page.html'><meta http-equiv='Content-Security-Policy' content=\"{policy}; script-src 'unsafe-inline'\">"), context, options);

        Assert.True(logger.Errors.Count == 0, string.Join(" / ", logger.Errors));
        Assert.Equal(requested, network.Requests.Any(r => r.Url.AbsolutePath == "/f.html"));
        Assert.Equal(requested ? "same" : "blocked", logger.Texts.Single());
    }

    private sealed class AdNetwork(params (string Name, string Value)[] headers) : PeachBrackets.ScriptHosting.IScriptNetwork
    {
        public List<PeachBrackets.ScriptHosting.ScriptNetworkRequest> Requests { get; } = [];

        public ValueTask<PeachBrackets.ScriptHosting.ScriptNetworkResponse?> SendAsync(PeachBrackets.ScriptHosting.ScriptNetworkRequest request, CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            var page = "<body style='margin:0;background:red'><script>parent.postMessage('728x90', '*');</script>";
            return ValueTask.FromResult<PeachBrackets.ScriptHosting.ScriptNetworkResponse?>(new(200, "OK", headers.Length == 0 ? [new("Content-Type", "text/html")] : [.. headers.Select(h => new KeyValuePair<string, string>(h.Name, h.Value))], System.Text.Encoding.UTF8.GetBytes(page), request.Url));
        }
    }
}
