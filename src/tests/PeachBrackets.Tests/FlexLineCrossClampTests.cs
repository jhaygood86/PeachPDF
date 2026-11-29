namespace PeachBrackets.Tests;

/// <summary>A single flex line is held to the container's own min and max cross size (CSS Flexbox 1 section 9.4 step 8), and the items stretched to it with it.</summary>
public class FlexLineCrossClampTests
{
    [Fact]
    public async Task AnItemStretchedInAnAutoHeightRowWithAMaxHeight_IsAsTallAsThatMaximum()
    {
        var (_, document) = await TestDocument.LoadAsync(TestDocument.Wrap(
            "<div id='o' style='display: flex; width: 100px; max-height: 100px'><div id='i' style='display: flex; width: 100px'><div style='height: 9999px'></div></div></div>"));

        Assert.Equal(75, document.GetElementBounds("o")!.Value.Height, 1);
        Assert.Equal(75, document.GetElementBounds("i")!.Value.Height, 1);
    }

    [Fact]
    public async Task AnItemStretchedInAnAutoHeightRowWithAMinHeight_IsAsTallAsThatMinimum()
    {
        var (_, document) = await TestDocument.LoadAsync(TestDocument.Wrap(
            "<div id='o' style='display: flex; min-height: 200px'><div id='i' style='width: 20px; height: 10px'></div><div id='j' style='width: 20px'></div></div>"));

        Assert.Equal(150, document.GetElementBounds("j")!.Value.Height, 1);
    }
}
