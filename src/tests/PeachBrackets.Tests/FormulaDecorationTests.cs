using PeachDrawing.Core;

namespace PeachBrackets.Tests;

/// <summary>A formula is an atomic inline: the decoration of the link it sits in is not drawn across it (CSS Text Decoration 3, section 2.4).</summary>
public class FormulaDecorationTests
{
    [Theory]
    [InlineData("<math><mspace width='40px' height='10px' style='background: #fff'/></math>")]
    [InlineData("<svg width='40' height='10'></svg>")]
    public async Task ALinkThatHoldsOnlyAnAtomicInline_IsNotUnderlined(string content)
    {
        var (context, document) = await TestDocument.LoadAsync(TestDocument.Wrap($"<style>body {{ margin: 0; background: #fff }} a {{ color: #00f }}</style><a href='#x'>{content}</a>"));
        var canvas = await TestDocument.PaintAsync(context, document);

        var blue = false;
        for (var y = 0; y < 40 && !blue; y++)
        {
            for (var x = 0; x < 40 && !blue; x++)
            {
                var (r, g, b, _) = TestDocument.Pixel(canvas, x, y);
                blue = b > 150 && r < 100 && g < 100;
            }
        }

        Assert.False(blue, "no underline is drawn under or across the atomic inline");
    }
}

/// <summary>A formula whose overflow clips holds what is in it to its padding edge, as a block container does.</summary>
public class FormulaOverflowTests
{
    [Fact]
    public async Task AFormulaWithOverflowHidden_ClipsItsContentToItsPaddingBox()
    {
        var (context, document) = await TestDocument.LoadAsync(TestDocument.Wrap(
            "<style>body { margin: 0; background: #fff } math { display: block; width: 20px; padding: 5px; font-size: 40px; overflow: hidden; color: #000 }</style><math id='m'><mn>text</mn></math>"));
        var canvas = await TestDocument.PaintAsync(context, document);

        var bounds = document.GetElementBounds("m")!.Value;
        var edge = (int)Math.Ceiling(bounds.X + bounds.Width) + 1;

        Assert.True(TestDocument.HasInk(canvas, (int)bounds.X, 0, edge - (int)bounds.X - 1, 80), "what is inside the padding box is drawn");
        Assert.False(TestDocument.HasInk(canvas, edge, 0, 100, 80), "nothing is drawn past it");
    }
}

/// <summary>A block formula is centered in its block, and held to the start edge when it does not fit (MathML Core, <c>display: block math</c>).</summary>
public class BlockFormulaPlacementTests
{
    private static async Task<(Rect Math, Rect Token)> BoundsAsync(string width, string direction)
    {
        var (_, document) = await TestDocument.LoadAsync(TestDocument.Wrap(
            $"<style>math {{ width: {width}; padding: 5px; font-size: 40px; {direction} }}</style><math id='m' display='block'><mn id='t'>text</mn></math>"));
        return (document.GetElementBounds("m")!.Value, document.GetElementBounds("t")!.Value);
    }

    [Fact]
    public async Task AFormulaThatFits_IsCenteredInItsBlock()
    {
        var (math, token) = await BoundsAsync("400px", "");

        var contentLeft = math.X + 3.75;
        var contentWidth = math.Width - 7.5;
        Assert.Equal(contentLeft + ((contentWidth - token.Width) / 2), token.X, 0);
    }

    [Fact]
    public async Task AFormulaThatDoesNotFit_StartsAtTheLeftUnderLeftToRight()
    {
        var (math, token) = await BoundsAsync("20px", "");

        Assert.Equal(math.X + 3.75, token.X, 0);
    }

    [Fact]
    public async Task AFormulaThatDoesNotFit_EndsAtTheRightUnderRightToLeft()
    {
        var (math, token) = await BoundsAsync("20px", "direction: rtl");

        Assert.Equal(math.X + math.Width - 3.75, token.X + token.Width, 0);
    }
}
