using PeachDrawing;
using PeachDrawing.Core;

namespace PeachBrackets.Tests;

/// <summary>What a shadow tree's own style sheets and a link to a <c>display: contents</c> element do to the page, compared with the page written without them.</summary>
public class ShadowTreeStyleGapTests
{
    private static async Task<byte[]> PaintAsync(string body, string head = "", bool animations = false)
    {
        var (context, document) = await TestDocument.LoadAsync(
            TestDocument.Wrap(body, head), new HtmlDocumentOptions { MediaType = MediaType.Screen, PageWidthPoints = 300, AnimationsEnabled = animations });
        using (document)
        {
            var page = document.Pages[0];
            using var canvas = context.CreateCanvas((int)Math.Ceiling(page.WidthPoints), (int)Math.Ceiling(page.HeightPoints));
            canvas.DrawRectangle(canvas.GetSolidBrush(PaintColor.FromArgb(255, 255, 255, 255)), 0, 0, page.WidthPoints, page.HeightPoints);
            await document.PaintPageAsync(0, canvas);
            return canvas.ToPixelBuffer().PremultipliedRgba.ToArray();
        }
    }

    private static async Task AssertSamePageAsync(string withShadow, string without, string shadowHead = "", string plainHead = "", bool animations = false)
    {
        var shadow = await PaintAsync(withShadow, shadowHead, animations);
        var plain = await PaintAsync(without, plainHead, animations);
        Assert.Contains(shadow, b => b != 255);
        Assert.True(shadow.AsSpan().SequenceEqual(plain), "The shadow tree page does not paint as the page written without one.");
    }

    [Fact]
    public Task HostContext_MatchesTheHostsAncestors_AndNotWhenNoneOfThemMatches() => AssertSamePageAsync(
        "<div class=yes><div><template shadowrootmode=open><style>:host-context(.yes) { background: rgb(255, 0, 0) } :host-context(.nope) { background: rgb(0, 0, 255) }</style><p style='margin:0'>x</p></template></div></div>",
        "<div class=yes><div style='background: rgb(255, 0, 0)'><p style='margin:0'>x</p></div></div>");

    [Fact]
    public Task ADeclarativeShadowTreesPropertyRegistration_AppliesToTheTreeWhenTheDocumentHasItsOwn() => AssertSamePageAsync(
        "<div><template shadowrootmode=open><style>@property --w { syntax: '<length>'; inherits: false; initial-value: 80pt } p { width: var(--w); background: rgb(255, 0, 0); margin: 0 }</style><p>x</p></template></div>",
        "<div><p style='width: 80pt; background: rgb(255, 0, 0); margin: 0'>x</p></div>",
        shadowHead: "<style>@property --other { syntax: '<length>'; inherits: false; initial-value: 1pt }</style>");

    [Fact]
    public Task ADeclarativeShadowTreesKeyframes_AreRegisteredAlongsideTheDocumentsWhenAnimationsRun() => AssertSamePageAsync(
        "<div><template shadowrootmode=open><style>@keyframes grow { from { width: 10pt } to { width: 100pt } } p { width: 10pt; background: rgb(255, 0, 0); margin: 0 }</style><p>x</p></template></div>",
        "<div><p style='width: 10pt; background: rgb(255, 0, 0); margin: 0'>x</p></div>",
        shadowHead: "<style>@keyframes other { from { opacity: 1 } to { opacity: 0.5 } }</style>",
        animations: true);

    [Fact]
    public async Task ALinkToADisplayContentsElement_StillFindsItsDestination_AndTargetCounterItsPage()
    {
        var (_, document) = await TestDocument.LoadAsync(
            TestDocument.Wrap("<p><a id=l href='#t'>see</a></p><div id=t style='display: contents'><p>Target</p></div>",
                "<style>#l::after { content: ' p.' target-counter(attr(href), page) }</style>"),
            new HtmlDocumentOptions { MediaType = MediaType.Screen, PageWidthPoints = 300, RecordTextRuns = true });
        using var _ = document;

        var link = Assert.Single(document.Annotations.Links, l => l.Anchor == "t");
        Assert.NotNull(link.Destination);
        Assert.Contains(" p.1", document.TextRuns[0].Text);
    }
}
