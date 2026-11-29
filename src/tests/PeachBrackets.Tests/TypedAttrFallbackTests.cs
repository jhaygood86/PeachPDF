using PeachDrawing;
using PeachDrawing.Core;

namespace PeachBrackets.Tests;

/// <summary>The cases of <c>attr()</c> where the attribute cannot supply the value: what is painted is what the declaration's fallback (or nothing) gives.</summary>
public class TypedAttrFallbackTests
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

    // The page with attr() paints as the page written with what the fallback says.
    [Theory]
    // An element with other attributes but not the one named reads nothing, so the fallback is used.
    [InlineData("div { width: attr(data-w px, 10px); background: blue }", "<div data-y=\"1\">t</div>", "div { width: 10px; background: blue }")]
    // An attribute that is empty supplies nothing to a typed read.
    [InlineData("div { width: attr(data-w px, 10px); background: blue }", "<div data-w=\"\">t</div>", "div { width: 10px; background: blue }")]
    // One that is not a number does not match the number syntax of a unit.
    [InlineData("div { width: attr(data-w px, 10px); background: blue }", "<div data-w=\"wide\">t</div>", "div { width: 10px; background: blue }")]
    // A type that is neither a unit, a percentage nor number nor type(): there is nothing to read it as.
    [InlineData("div { width: attr(data-w 1x, 10px); background: blue }", "<div data-w=\"80\">t</div>", "div { width: 10px; background: blue }")]
    // No attribute name at all.
    [InlineData("div { width: attr(% px, 10px); background: blue }", "<div data-w=\"80\">t</div>", "div { width: 10px; background: blue }")]
    // The url type is left out: an attribute does not get to say what the page loads.
    [InlineData("div { background: attr(data-b type(<url>), blue) }", "<div data-b=\"x.png\">t</div>", "div { background: blue }")]
    // A name that differs only in a non-ASCII letter's case is a different attribute.
    [InlineData("div { width: attr(data-ø px, 10px); background: blue }", "<div data-Ø=\"80\">t</div>", "div { width: 10px; background: blue }")]
    // A string type with no attribute and no fallback is the empty string.
    [InlineData("div::after { content: attr(data-t raw-string) }", "<div data-y=\"1\">t</div>", "div::after { content: \"\" }")]
    public async Task WhenTheAttributeCannotSupplyTheValue_TheFallbackIsWhatIsPainted(string css, string html, string literalCss)
    {
        var withAttr = await PaintAsync($"<style>{css}</style>{html}");
        var written = await PaintAsync($"<style>{literalCss}</style>{html}");

        Assert.True(withAttr.AsSpan().SequenceEqual(written));
    }

    [Fact]
    public async Task ANumberTypedAttribute_AndAnUpperCaseAttributeName_AreRead()
    {
        var withAttr = await PaintAsync("<style>div { opacity: attr(DATA-O number, 1); background: blue }</style><div data-o=\"0.5\">t</div>");
        var written = await PaintAsync("<style>div { opacity: 0.5; background: blue }</style><div>t</div>");
        var opaque = await PaintAsync("<style>div { opacity: 1; background: blue }</style><div>t</div>");

        Assert.True(withAttr.AsSpan().SequenceEqual(written));
        Assert.False(withAttr.AsSpan().SequenceEqual(opaque));
    }
}
