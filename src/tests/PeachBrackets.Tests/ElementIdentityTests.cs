using PeachBrackets.Accessibility;
using PeachDrawing;

namespace PeachBrackets.Tests;

/// <summary>
/// What a page keeps about an element while the document is made again from its source (a full restyle): the pointer and focus state, form values, scroll
/// positions and the ids the accessibility tree gives. They are pinned here the way a host sees them, so the way the engine names an element can change without
/// the host noticing.
/// </summary>
public class ElementIdentityTests
{
    // The checked box restyles #later with a rule the incremental path leaves to a full restyle (a general sibling after a form-state class).
    private const string Head = """
        <style>
        @page { margin: 0 }
        #hot { height: 30px; background: rgb(0,0,255) }
        #hot:hover { background: rgb(255,0,0) }
        #box:checked ~ #later { color: rgb(255,0,0); height: 11px }
        #scroller { height: 40px; width: 80px; overflow: auto }
        #tall { height: 400px }
        </style>
        """;

    private const string Body = """
        <div id=hot></div><input id=name><input id=box type=checkbox><div id=later>later</div>
        <div id=scroller><div id=tall>tall</div></div><p id=split>one <span id=wrap>two three four five six seven eight nine ten</span> end</p>
        """;

    private static async Task<(RasterRenderContext Context, HtmlDocument Document, PeachDrawing.Core.Canvas Measuring)> LoadAsync()
    {
        var (context, document) = await TestDocument.LoadAsync(TestDocument.Wrap(Body, Head), new HtmlDocumentOptions { MediaType = MediaType.Screen });
        return (context, document, context.CreateCanvas(1, 1));
    }

    private static List<string> Ids(AccessibilityNode node)
    {
        var ids = new List<string> { node.Id };
        foreach (var child in node.Children)
            ids.AddRange(Ids(child));
        return ids;
    }

    [Fact]
    public async Task HoverFocusValueAndScrollSurviveARestyleOfAnotherElement()
    {
        var (context, document, measuring) = await LoadAsync();
        var hot = document.GetElementBounds("hot")!.Value;
        await document.SetPointerStateAsync(0, hot.X + 2, hot.Y + 2, pressed: false, measuring);
        await document.SetFocusAsync(document.GetElement("name"), true, measuring);
        document.SetValue(document.GetElement("name")!, "typed");
        document.ScrollBy(document.GetElement("scroller")!, 0, 25, ScrollBehavior.Instant);
        var scrolled = document.GetScrollMetrics(document.GetElement("scroller")!)!.Value.Y;
        var focused = document.FocusedNode?.Id;
        Assert.NotNull(focused);

        document.SetChecked(document.GetElement("box")!, true);
        var result = await document.RestyleFormAsync(measuring);

        Assert.True(result.Applied);
        Assert.Equal(focused, document.FocusedNode?.Id);
        Assert.Equal("typed", document.GetFormState(document.GetElement("name")!)!.Value.Value);
        Assert.NotEqual(0, scrolled);
        Assert.Equal(scrolled, document.GetScrollMetrics(document.GetElement("scroller")!)!.Value.Y);
        using var canvas = await TestDocument.PaintAsync(context, document);
        var pixel = TestDocument.Pixel(canvas, (int)(hot.X + 2), (int)(hot.Y + 2));
        Assert.True(pixel is { R: > 200, B: < 60 }, "the element under the pointer is still hovered");
    }

    [Fact]
    public async Task AccessibilityIdsAreTheSameAfterARestyle()
    {
        var (_, document, measuring) = await LoadAsync();
        var before = Ids(document.GetAccessibilityTree().Root);

        document.SetChecked(document.GetElement("box")!, true);
        await document.RestyleFormAsync(measuring);

        Assert.Equal(before, Ids(document.GetAccessibilityTree().Root));
    }

    [Fact]
    public async Task ASplitInlineKeepsOneBoundsAcrossARestyle()
    {
        var (_, document, measuring) = await LoadAsync();
        var before = document.GetElementBounds("wrap");

        document.SetChecked(document.GetElement("box")!, true);
        await document.RestyleFormAsync(measuring);

        Assert.NotNull(before);
        var after = document.GetElementBounds("wrap");
        Assert.Equal(before!.Value.X, after!.Value.X, 3);
        Assert.Equal(before.Value.Width, after.Value.Width, 3);
    }

    [Fact]
    public async Task AHandleIsTheSameElementAfterTheDocumentIsMadeAgain_AndStillWorks()
    {
        var (_, document, measuring) = await LoadAsync();
        var scroller = document.GetElement("scroller")!;
        var name = document.GetElement("name")!;

        document.SetChecked(document.GetElement("box")!, true);
        await document.RestyleFormAsync(measuring);

        Assert.Equal(scroller, document.GetElement("scroller"));
        Assert.Equal(scroller.GetHashCode(), document.GetElement("scroller")!.GetHashCode());
        Assert.NotEqual(scroller, name);
        document.ScrollBy(scroller, 0, 20, ScrollBehavior.Instant);
        Assert.NotEqual(0, document.GetScrollMetrics(document.GetElement("scroller")!)!.Value.Y);
        Assert.True((await document.SetFocusAsync(name, true, measuring)).Applied);
        Assert.NotNull(document.FocusedNode);
    }
}
