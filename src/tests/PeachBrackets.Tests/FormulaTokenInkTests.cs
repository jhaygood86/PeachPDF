namespace PeachBrackets.Tests;

/// <summary>A token reaches as far right as its ink does, so the slanted glyph of an italic token does not hang out of the box it is set in (and over what follows it).</summary>
public class FormulaTokenInkTests
{
    [Fact]
    public async Task TheInkOfAnItalicTokenEndsInsideItsBounds()
    {
        var (context, document) = await TestDocument.LoadAsync(TestDocument.Wrap(
            "<style>body { margin: 0; background: #fff } math { color: #000; font-size: 64px }</style><math><mi id='t' style='font-style: italic'>fff</mi></math>"));
        var canvas = await TestDocument.PaintAsync(context, document);

        var bounds = document.GetElementBounds("t")!.Value;
        var edge = (int)Math.Ceiling(bounds.X + bounds.Width) + 1;

        Assert.False(TestDocument.HasInk(canvas, edge, 0, 40, 120), "nothing of the token is drawn to the right of its box");
    }
}
