using PeachDrawing;
using PeachDrawing.Core;

namespace PeachBrackets.Tests;

/// <summary>CSS Values 5 <c>attr()</c> with a type or a fallback: the attribute is read when the value is computed, and what it holds is what the declaration says.</summary>
public class TypedAttrTests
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

    // What the page paints is the same as the page written without attr(): the declaration's value is what the attribute held.
    [Theory]
    [InlineData("div { color: attr(data-x type(<color>), red) }", "<div data-x=\"green\">t</div>", "div { color: green }", "<div>t</div>")]
    [InlineData("div { color: attr(DATA-X type(<color>), red) }", "<div data-x=\"green\">t</div>", "div { color: green }", "<div>t</div>")]
    [InlineData("div { color: attr(data-x type(<color>), green) }", "<div data-x=\"nonsense\">t</div>", "div { color: green }", "<div>t</div>")]
    [InlineData("div { color: attr(data-x type(<color>), green) }", "<div>t</div>", "div { color: green }", "<div>t</div>")]
    [InlineData("div { width: attr(data-w px, 10px); background: blue }", "<div data-w=\"80\">t</div>", "div { width: 80px; background: blue }", "<div>t</div>")]
    [InlineData("div { width: attr(data-w %, 10px); background: blue }", "<div data-w=\"50\">t</div>", "div { width: 50%; background: blue }", "<div>t</div>")]
    [InlineData("div::after { content: attr(data-t raw-string) }", "<div data-t=\"a &quot;b&quot;\"></div>", "div::after { content: \"a \\\"b\\\"\" }", "<div></div>")]
    [InlineData("div::after { content: attr(data-t, \"none\") }", "<div></div>", "div::after { content: \"none\" }", "<div></div>")]
    public async Task TheAttribute_IsReadAsTheTypeSays(string css, string html, string literalCss, string literalHtml)
    {
        var withAttr = await PaintAsync($"<style>{css}</style>{html}");
        var written = await PaintAsync($"<style>{literalCss}</style>{literalHtml}");

        Assert.Contains(withAttr, b => b != 255);
        Assert.True(withAttr.AsSpan().SequenceEqual(written));
    }

    [Fact]
    public async Task AnAttributeThatIsNotTheType_WithNoFallback_DropsTheDeclaration()
    {
        var invalid = await PaintAsync("<style>div { color: attr(data-x type(<color>)) }</style><div data-x=\"nonsense\">t</div>");
        var plain = await PaintAsync("<style>div { }</style><div data-x=\"nonsense\">t</div>");

        Assert.True(invalid.AsSpan().SequenceEqual(plain));
    }

    [Fact]
    public async Task AnElementsOwnAttribute_IsReadForEachOfThem_NotTheFirstOnesShared()
    {
        var withAttr = await PaintAsync("<style>div { color: attr(data-c type(<color>)) }</style><div data-c=\"red\">a</div><div data-c=\"blue\">a</div>");
        var written = await PaintAsync("<style>.r { color: red } .b { color: blue }</style><div class=\"r\">a</div><div class=\"b\">a</div>");
        var same = await PaintAsync("<style>.r { color: red }</style><div class=\"r\">a</div><div class=\"r\">a</div>");

        Assert.True(withAttr.AsSpan().SequenceEqual(written));
        Assert.False(withAttr.AsSpan().SequenceEqual(same));
    }

    [Fact]
    public async Task ACharacterAfterALessThanSign_IsKept_SoTheTypeNamesItsSyntax()
    {
        // `<color>` once lost its `c` in the tokenizer, so no type() syntax could be read.
        var withAttr = await PaintAsync("<style>div { color: attr(data-x type(<color>), red) }</style><div data-x=\"green\">t</div>");
        var fallback = await PaintAsync("<style>div { color: red }</style><div data-x=\"green\">t</div>");

        Assert.False(withAttr.AsSpan().SequenceEqual(fallback));
    }
}
