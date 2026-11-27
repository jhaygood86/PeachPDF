namespace PeachBrackets.Tests;

/// <summary>Text split at a place a line may end (a hyphen) is as wide as when it is shaped whole: the font's kerning across the split is kept.</summary>
public class TextKerningAcrossBreaksTests
{
    private static async Task<double> WidthAsync(string text)
    {
        var (_, document) = await TestDocument.LoadAsync(TestDocument.Wrap($"<p style='font-size: 80px; white-space: nowrap'><span id='t'>{text}</span></p>"));
        return document.GetElementBounds("t")!.Value.Width;
    }

    [Theory]
    [InlineData("annotation-xml", "annotation&#8209;xml")]
    [InlineData("a-v", "a&#8209;v")]
    public async Task AHyphenatedWord_IsAsWideAsTheSameWordWithNoPlaceToBreak(string breakable, string unbreakable)
    {
        Assert.Equal(await WidthAsync(unbreakable), await WidthAsync(breakable), 2);
    }
}
