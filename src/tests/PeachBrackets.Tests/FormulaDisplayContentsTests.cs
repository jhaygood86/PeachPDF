using PeachDrawing;
using PeachDrawing.Core;

namespace PeachBrackets.Tests;

/// <summary>MathML Core 3.1.3: an element of a formula that is <c>display: contents</c> computes to <c>none</c>, as it takes no part in the formula's layout.</summary>
public class FormulaDisplayContentsTests
{
    private static async Task<byte[]> PaintAsync(string body)
    {
        var (context, document) = await TestDocument.LoadAsync(TestDocument.Wrap(body), new HtmlDocumentOptions { MediaType = MediaType.Screen, PageWidthPoints = 300 });
        using (document)
        {
            var page = document.Pages[0];
            using var canvas = context.CreateCanvas((int)Math.Ceiling(page.WidthPoints), (int)Math.Ceiling(page.HeightPoints));
            canvas.DrawRectangle(canvas.GetSolidBrush(PaintColor.FromArgb(255, 255, 255, 255)), 0, 0, page.WidthPoints, page.HeightPoints);
            await document.PaintPageAsync(0, canvas);
            return canvas.ToPixelBuffer().PremultipliedRgba.ToArray();
        }
    }

    [Fact]
    public async Task AFormulaElementThatIsDisplayContents_TakesNoPartInTheFormula()
    {
        var withContents = await PaintAsync("<math style='font-size: 30px'><mrow style='display: contents'><mi>x</mi></mrow><mi>y</mi></math>");
        var without = await PaintAsync("<math style='font-size: 30px'><mi>y</mi></math>");
        var shown = await PaintAsync("<math style='font-size: 30px'><mrow><mi>x</mi></mrow><mi>y</mi></math>");

        Assert.Contains(withContents, b => b != 255);
        Assert.True(withContents.AsSpan().SequenceEqual(without));
        Assert.False(withContents.AsSpan().SequenceEqual(shown));
    }

    [Fact]
    public async Task AnHtmlElementOutsideAFormula_IsStillFlattenedByDisplayContents()
    {
        var withContents = await PaintAsync("<div><span style='display: contents'>text</span></div>");
        var plain = await PaintAsync("<div>text</div>");

        Assert.True(withContents.AsSpan().SequenceEqual(plain));
    }
}
