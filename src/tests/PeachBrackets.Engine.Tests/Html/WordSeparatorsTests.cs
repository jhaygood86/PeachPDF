using PeachBrackets.Html.Dom;

namespace PeachBrackets.Engine.Tests.Html;

/// <summary>The word separators CSS Text 3 §7.1 lists, the supplementary ones as surrogate pairs.</summary>
public class WordSeparatorsTests
{
    [Theory]
    [InlineData("a b", 1, 1)]
    [InlineData("a b", 1, 1)]
    [InlineData("a፡b", 1, 1)]
    [InlineData("a\U00010100b", 1, 2)]
    [InlineData("a\U00010101b", 1, 2)]
    [InlineData("a\U0001039Fb", 1, 2)]
    [InlineData("a\U0001091Fb", 1, 2)]
    // A supplementary character with the same high surrogate that is not a separator, then a space.
    [InlineData("\U00010102 b", 2, 1)]
    [InlineData("\U00010900 b", 2, 1)]
    public void FindsTheSeparatorAndItsLength(string text, int index, int length)
    {
        Assert.Equal(index, WordSeparators.IndexOf(text, out var found));
        Assert.Equal(length, found);
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("a\t b")]
    [InlineData("\U00010102\U00010900")]
    // A lone high surrogate, and one at the end.
    [InlineData("a\uD800b")]
    [InlineData("a\uD800")]
    public void FindsNoneWhereThereIsNone(string text)
    {
        Assert.Equal(-1, WordSeparators.IndexOf(text, out var length));
        Assert.Equal(0, length);
        Assert.False(WordSeparators.Contains(text));
        Assert.Equal(0, WordSeparators.Count(text));
    }

    [Fact]
    public void CountsEverySeparator()
    {
        Assert.Equal(5, WordSeparators.Count("a b c፡d\U00010100e\U0001091F\U00010102"));
    }
}
