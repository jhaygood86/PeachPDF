namespace PeachBrackets.Tests;

/// <summary>What an operator of a formula is drawn as.</summary>
public class FormulaOperatorTextTests
{
    private static async Task<(double Width, double Height)> SizeOfAsync(string operatorMarkup)
    {
        var (_, document) = await TestDocument.LoadAsync(TestDocument.Wrap($"<math style='font-size: 40px'><mo id='o'>{operatorMarkup}</mo></math>"));
        var bounds = document.GetElementBounds("o")!.Value;
        return (bounds.Width, bounds.Height);
    }

    [Fact]
    public async Task AHyphenMinusOperator_IsDrawnAsTheMinusSign()
    {
        var hyphen = await SizeOfAsync("-");
        var minus = await SizeOfAsync("&#x2212;");

        Assert.Equal(minus.Width, hyphen.Width, 3);
        Assert.Equal(minus.Height, hyphen.Height, 3);
    }

    [Fact]
    public async Task AHyphenInsideAnIdentifier_IsLeftAlone()
    {
        var (_, document) = await TestDocument.LoadAsync(TestDocument.Wrap("<math style='font-size: 40px'><mi id='a'>a-b</mi><mi id='b'>a&#x2212;b</mi></math>"));

        var hyphen = document.GetElementBounds("a")!.Value.Width;
        var minus = document.GetElementBounds("b")!.Value.Width;

        Assert.NotEqual(minus, hyphen, 3);
    }
}
