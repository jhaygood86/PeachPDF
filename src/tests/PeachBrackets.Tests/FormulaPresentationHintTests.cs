namespace PeachBrackets.Tests;

/// <summary>The attributes of a formula that stand for style (presentational hints) lose to what the author declares, and win over what the user agent does.</summary>
public class FormulaPresentationHintTests
{
    private static async Task<double> WidthOfAsync(string attributes)
    {
        var (_, document) = await TestDocument.LoadAsync(TestDocument.Wrap($"<math style='font-size: 40px'><mtext id='t' {attributes}>XXXX</mtext></math>"));
        return document.GetElementBounds("t")!.Value.Width;
    }

    [Fact]
    public async Task TheScriptlevelAttribute_SetsTheDepth_WhenTheAuthorDeclaresNone()
    {
        var plain = await WidthOfAsync("");
        var hinted = await WidthOfAsync("scriptlevel='1'");

        Assert.True(hinted < plain, $"one level deeper is smaller: {hinted} / {plain}");
    }

    [Fact]
    public async Task AnAuthorMathDepth_WinsOverTheScriptlevelAttribute_EvenWhenItIsTheDepthTheElementHadAnyway()
    {
        var plain = await WidthOfAsync("");
        var declared = await WidthOfAsync("scriptlevel='1' style='math-depth: 0'");

        Assert.Equal(plain, declared, 3);
    }
}
