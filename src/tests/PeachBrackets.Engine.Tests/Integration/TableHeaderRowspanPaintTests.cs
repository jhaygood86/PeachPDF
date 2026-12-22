using PeachBrackets.Engine.Tests.TestSupport;
using System.Threading.Tasks;
using Xunit;

namespace PeachBrackets.Engine.Tests.Integration;

/// <summary>
/// A header cell whose <c>rowspan</c> reaches into the body leaves a placeholder in the body row it reaches. Its fragment under its own row
/// already holds the whole cell, so showing it again through the placeholder drew its content twice in the same place.
/// </summary>
public class TableHeaderRowspanPaintTests
{
    private static string Page(string body) =>
        "<!DOCTYPE html><html><head><meta charset='utf-8'><style>@page { size: 300pt 250pt; margin: 20pt } " +
        "body { margin:0; font-family: Arial; font-size: 10pt; line-height: 12pt }</style></head><body>" + body + "</body></html>";

    [Theory]
    [InlineData("<thead><tr><th>w1_1</th><th rowspan='2'>w1_2</th></tr></thead><tbody><tr></tr><tr><td>w1_3</td><td>w1_4</td></tr></tbody>")]
    [InlineData("<thead><tr><th>w1_1</th><th rowspan='2'>w1_2</th></tr></thead><tbody><tr><td>w1_5</td></tr><tr><td>w1_3</td><td>w1_4</td></tr></tbody>")]
    [InlineData("<tbody><tr><td>w1_1</td><td rowspan='3'>w1_2</td></tr><tr></tr><tr><td>w1_3</td></tr></tbody>")]
    [InlineData("<tbody><tr><td>w1_1</td></tr></tbody><tfoot><tr><td rowspan='2'>w1_2</td><td>w1_3</td></tr></tfoot>")]
    public async Task ARowspanCell_IsPaintedOnce(string rows)
    {
        var html = Page($"<table>{rows}</table>");

        var (visible, _) = await PaintedWords.LayOutAndCollectVisibleAsync(html);
        var (lost, doubled) = PaintedWords.Diff(html, visible);

        Assert.Empty(lost);
        Assert.Empty(doubled);
    }
}
