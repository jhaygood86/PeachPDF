using PeachDrawing;
using PeachDrawing.Core;

namespace PeachBrackets.Tests;

/// <summary><see cref="HtmlDocumentOptions.EnableTexMath"/>: LaTeX in a document is drawn as the MathML it stands for.</summary>
public class TexMathTests
{
    private static async Task<byte[]> PaintAsync(string body, bool tex)
    {
        var options = new HtmlDocumentOptions { MediaType = MediaType.Screen, PageWidthPoints = 300, EnableTexMath = tex };
        var (context, document) = await TestDocument.LoadAsync(TestDocument.Wrap(body), options);
        using (document)
        {
            var page = document.Pages[0];
            using var canvas = context.CreateCanvas((int)Math.Ceiling(page.WidthPoints), (int)Math.Ceiling(page.HeightPoints));
            canvas.DrawRectangle(canvas.GetSolidBrush(PaintColor.FromArgb(255, 255, 255, 255)), 0, 0, page.WidthPoints, page.HeightPoints);
            await document.PaintPageAsync(0, canvas);
            return canvas.ToPixelBuffer().PremultipliedRgba.ToArray();
        }
    }

    [Theory]
    [InlineData("<p>\\(\\frac{a}{b}\\)</p>", "<p><math><mfrac><mi>a</mi><mi>b</mi></mfrac></math></p>")]
    [InlineData("<p>$x^2+1$</p>", "<p><math><mrow><msup><mi>x</mi><mn>2</mn></msup><mo>+</mo><mn>1</mn></mrow></math></p>")]
    [InlineData("<p><span class=\"math\">\\(\\sqrt{x}\\)</span></p>", "<p><span class=\"math\"><math><msqrt><mi>x</mi></msqrt></math></span></p>")]
    [InlineData("<div class=\"math\">\\[a_i\\]</div>", "<div class=\"math\"><math display=\"block\"><msub><mi>a</mi><mi>i</mi></msub></math></div>")]
    public async Task LaTeX_IsDrawnAsItsMathMl(string tex, string mathml)
    {
        var fromTex = await PaintAsync(tex, tex: true);
        var written = await PaintAsync(mathml, tex: false);

        Assert.Contains(fromTex, b => b != 255);
        Assert.True(fromTex.AsSpan().SequenceEqual(written));
    }

    [Fact]
    public async Task WithTheOptionOff_TheTextIsLeftAsWritten()
    {
        var off = await PaintAsync("<p>$x^2$</p>", tex: false);
        var on = await PaintAsync("<p>$x^2$</p>", tex: true);

        Assert.False(off.AsSpan().SequenceEqual(on));
    }

    [Fact]
    public async Task CodeAndPreformattedText_AreNotRewritten()
    {
        var plain = await PaintAsync("<p><code>$x^2$</code></p>", tex: false);
        var rewritten = await PaintAsync("<p><code>$x^2$</code></p>", tex: true);

        Assert.True(plain.AsSpan().SequenceEqual(rewritten));
    }
}
