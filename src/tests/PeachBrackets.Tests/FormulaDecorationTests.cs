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
