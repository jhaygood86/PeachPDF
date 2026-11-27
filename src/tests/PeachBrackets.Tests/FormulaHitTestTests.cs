using PeachDrawing.Core;

namespace PeachBrackets.Tests;

/// <summary>The elements of a formula are found under a point, and take part in pointer state, as the boxes of the rest of a document do.</summary>
public class FormulaHitTestTests
{
    private const string Formula =
        "<math style='font-size: 20px'><mfrac id='f' style='background: lightblue'><mrow id='num' style='background: yellow'><mi id='a'>a</mi><mo id='plus'>+</mo><mi id='b'>b</mi></mrow><mn id='den'>2</mn></mfrac></math>";

    private static (double X, double Y) Center(HtmlDocument document, string id)
    {
        var bounds = document.GetElementBounds(id)!.Value;
        return (bounds.X + (bounds.Width / 2), bounds.Y + (bounds.Height / 2));
    }

    [Theory]
    [InlineData("a")]
    [InlineData("plus")]
    [InlineData("b")]
    [InlineData("den")]
    public async Task TheInnermostElementUnderAPoint_IsFound(string id)
    {
        var (_, document) = await TestDocument.LoadAsync(TestDocument.Wrap(Formula));

        var (x, y) = Center(document, id);

        Assert.Equal(id, document.GetElementAt(0, x, y)?.Id);
    }

    [Fact]
    public async Task APointInAnElementButNotInItsChildren_FindsTheElement()
    {
        var (_, document) = await TestDocument.LoadAsync(TestDocument.Wrap(Formula));

        // The row's own box is wider than its three tokens only where it has padding; the fraction's bar sits in the fraction, not in a child.
        var fraction = document.GetElementBounds("f")!.Value;
        var numerator = document.GetElementBounds("num")!.Value;
        var x = fraction.X + (fraction.Width / 2);
        var y = (numerator.Bottom + document.GetElementBounds("den")!.Value.Y) / 2;

        Assert.Equal("f", document.GetElementAt(0, x, y)?.Id);
    }

    [Fact]
    public async Task APointOutsideTheFormula_FindsNothingOfIt()
    {
        var (_, document) = await TestDocument.LoadAsync(TestDocument.Wrap(Formula));

        var fraction = document.GetElementBounds("f")!.Value;

        Assert.NotEqual("f", document.GetElementAt(0, fraction.Right + 20, fraction.Y + 2)?.Id);
    }

    [Fact]
    public async Task AnElementOfAFormula_IsHoveredWhenThePointerIsOverIt_AndItsAncestorsToo()
    {
        var (context, document) = await TestDocument.LoadAsync(TestDocument.Wrap("<style>#plus:hover { padding-left: 30pt } #num:hover { margin-right: 20pt }</style>" + Formula));
        using var measuring = context.CreateCanvas(1, 1);
        var before = document.GetElementBounds("plus")!.Value.Width;
        var rowBefore = document.GetElementBounds("num")!.Value.Width;

        var (x, y) = Center(document, "plus");
        var result = await document.SetPointerStateAsync(0, x, y, false, measuring);

        Assert.True(document.GetElementBounds("plus")!.Value.Width > before + 20, $"applied={result.Applied} reason={result.Reason} regions={result.DirtyRegions.Count} hit={document.GetElementAt(0, x, y)?.Id} now={document.GetElementBounds("plus")!.Value.Width} was={before}");
        Assert.True(document.GetElementBounds("num")!.Value.Width > rowBefore, "the row it is in is hovered too, and holds the wider operator");
    }

    [Fact]
    public async Task TheCursorOfAnElementOfAFormula_IsTheOneItAsksFor()
    {
        var (_, document) = await TestDocument.LoadAsync(TestDocument.Wrap("<style>#plus { cursor: pointer }</style>" + Formula));

        var (x, y) = Center(document, "plus");
        Assert.Equal(CursorShape.Pointer, document.GetCursorAt(0, x, y).Shape);

        (x, y) = Center(document, "den");
        Assert.NotEqual(CursorShape.Pointer, document.GetCursorAt(0, x, y).Shape);
    }

    [Fact]
    public async Task ALinkInsideAFormula_IsALinkOfTheDocument_WhereItIsDrawn()
    {
        var (_, document) = await TestDocument.LoadAsync(TestDocument.Wrap("<p>see <math style='font-size: 20px'><mrow><mi>x</mi><a id='l' href='https://example.com/x'><mi id='y'>y</mi></a></mrow></math></p>"));

        var link = Assert.Single(document.Annotations.Links);

        Assert.Equal("https://example.com/x", link.Uri);
        var (x, y) = Center(document, "y");
        Assert.True(link.Bounds.Contains(x, y), "the link covers what it holds");
    }

    [Fact]
    public async Task AnAbsolutelyPositionedElement_IsAFragmentWhereItsOffsetsPutIt()
    {
        var (_, document) = await TestDocument.LoadAsync(TestDocument.Wrap("<p style='margin:0'><math><mspace id='m' width='80px' height='60px' style='position: absolute; top: 120px; left: 40px; background: green'/></math></p>"));

        var bounds = document.GetElementBounds("m")!.Value;

        Assert.True(bounds.Y > 80, $"placed by top: {bounds}");
        Assert.Equal("m", document.GetElementAt(0, bounds.X + 5, bounds.Y + 5)?.Id);
    }
    [Fact]
    public async Task ABlockFormulaWithADepth_StartsAtTheTopOfItsBox()
    {
        var (_, document) = await TestDocument.LoadAsync(TestDocument.Wrap("<div style='margin:0'><math display='block' style='font-size: 20px'><mrow><mspace depth='5em'/><mi id='a'>x</mi></mrow></math></div>"));

        var bounds = document.GetElementBounds("a")!.Value;

        Assert.True(bounds.Y < 40, $"the formula is not lowered by what hangs below it: {bounds}");
    }
    [Fact]
    public async Task ABlockFormula_IsAsTallAsWhatItHolds_WithNoLineStrutBelowIt()
    {
        var (_, document) = await TestDocument.LoadAsync(TestDocument.Wrap("<math id='m' display='block' style='font-size: 20px'><mspace id='s' width='50px' height='100px'/></math>"));

        var formula = document.GetElementBounds("m")!.Value;
        var space = document.GetElementBounds("s")!.Value;

        Assert.Equal(space.Height, formula.Height, 1);
    }
}
