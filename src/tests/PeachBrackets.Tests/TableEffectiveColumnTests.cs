namespace PeachBrackets.Tests;

/// <summary>A colspan that reaches past the last column any cell starts in adds no column: no room and no spacing (the effective columns of Blink and Gecko).</summary>
public class TableEffectiveColumnTests
{
    private static async Task<double> TableWidthAsync(int headerSpan)
    {
        var (_, document) = await TestDocument.LoadAsync(TestDocument.Wrap(
            $"<table id='t' border='1'><tr><th colspan='{headerSpan}'>H</th></tr><tr><td>a</td><td>b</td><td>c</td><td>d</td></tr></table>"));
        return document.GetElementBounds("t")!.Value.Width;
    }

    [Fact]
    public async Task AHeaderSpanningMoreColumnsThanTheTableHas_IsAsWideAsOneSpanningExactlyThem()
    {
        Assert.Equal(await TableWidthAsync(4), await TableWidthAsync(6), 3);
        Assert.Equal(await TableWidthAsync(4), await TableWidthAsync(100), 3);
    }
}
