namespace PeachBrackets.Tests;

/// <summary>
/// An <c>annotation-xml</c> whose encoding says its content is HTML is an HTML integration point: the block elements in it are HTML, and stay in the formula
/// instead of ending it (and the paragraph around it).
/// </summary>
public class FormulaAnnotationParsingTests
{
    [Theory]
    [InlineData("text/html")]
    [InlineData("TEXT/HTML")]
    [InlineData("application/xhtml+xml")]
    public async Task AParagraphInAnHtmlAnnotation_StaysInTheFormula(string encoding)
    {
        var (_, document) = await TestDocument.LoadAsync(TestDocument.Wrap(
            $"<p id='o' style='margin:0'>before <math id='m'><semantics><mi id='a'>a</mi><annotation-xml encoding='{encoding}'><p>inner</p></annotation-xml></semantics></math> after</p>"));

        var paragraph = document.GetElementBounds("o")!.Value;
        var formula = document.GetElementBounds("m");

        Assert.NotNull(formula);
        Assert.True(paragraph.Contains(formula.Value.X + 1, formula.Value.Y + 1), "the formula is in its paragraph");
        Assert.Single(document.Pages);
        Assert.True(document.GetElementBounds("a") is not null, "the formula has its own content");
    }
}

/// <summary>An annotation is not drawn (the user agent's <c>display</c> for it is <c>none</c>) unless the author gives it a display, and then it is set with the formula.</summary>
public class FormulaAnnotationDisplayTests
{
    private static async Task<double> FormulaWidthAsync(string css)
    {
        var (_, document) = await TestDocument.LoadAsync(TestDocument.Wrap(
            $"<style>{css}</style><p><math id='m'><semantics><mtext></mtext><annotation>annotation text</annotation></semantics></math></p>"));
        return document.GetElementBounds("m")!.Value.Width;
    }

    [Fact]
    public async Task AnAnnotationWithoutADisplayIsNotDrawn()
    {
        Assert.True(await FormulaWidthAsync("") < 1);
    }

    [Fact]
    public async Task AnAnnotationGivenADisplayIsSetAsTextAfterTheFirstChild()
    {
        Assert.True(await FormulaWidthAsync("annotation { display: initial }") > 20);
    }
}
