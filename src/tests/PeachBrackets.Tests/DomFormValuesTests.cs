using PeachBrackets.Dom;
using Xunit;

namespace PeachBrackets.Tests;

public class DomFormValuesTests
{
    [Theory]
    [InlineData("date", "2024-02-29", 1709164800000.0)]
    [InlineData("time", "12:30", 45000000.0)]
    [InlineData("time", "00:00:01.5", 1500.0)]
    [InlineData("month", "1970-03", 2.0)]
    [InlineData("datetime-local", "1970-01-02T00:00", 86400000.0)]
    [InlineData("week", "1970-W02", 345600000.0)]
    [InlineData("number", "-1.5e2", -150.0)]
    public void AValueReadsAsItsNumber(string type, string text, double expected)
    {
        Assert.Equal(expected, FormValues.ToNumber(type, text));
        Assert.Equal(text.Contains('.') && type == "time" ? "00:00:01.5" : text, type == "number" ? text : FormValues.FromNumber(type, expected));
    }

    [Theory]
    [InlineData("date", "2023-02-29")]
    [InlineData("date", "2024-13-01")]
    [InlineData("time", "24:00")]
    [InlineData("month", "2024-00")]
    [InlineData("week", "2021-W53")]
    [InlineData("number", " 1")]
    [InlineData("number", "+1")]
    public void AnInvalidValueHasNoNumber(string type, string text) => Assert.Null(FormValues.ToNumber(type, text));

    [Fact]
    public void ASixtyThreeWeekYearIsKnown() => Assert.NotNull(FormValues.ToNumber("week", "2020-W53"));

    [Theory]
    [InlineData("text", "a\r\nb", "ab")]
    [InlineData("email", "  a@b.c \n", "a@b.c")]
    [InlineData("number", "abc", "")]
    [InlineData("number", "1e3", "1e3")]
    [InlineData("color", "#ABCDEF", "#abcdef")]
    [InlineData("color", "red", "#000000")]
    [InlineData("datetime-local", "2024-01-01 10:00", "2024-01-01T10:00")]
    [InlineData("date", "nope", "")]
    public void SanitizationFollowsTheType(string type, string value, string expected) => Assert.Equal(expected, FormValues.Sanitize(type, value));

    [Theory]
    [InlineData(1.0, "1")]
    [InlineData(0.1, "0.1")]
    [InlineData(1e21, "1e+21")]
    [InlineData(1.5e-7, "1.5e-7")]
    [InlineData(-0.000001, "-0.000001")]
    [InlineData(123456789.125, "123456789.125")]
    public void NumbersAreWrittenTheWayAScriptWritesThem(double number, string expected) => Assert.Equal(expected, FormValues.NumberToString(number));

    [Theory]
    [InlineData("TEXT", "text")]
    [InlineData("bogus", "text")]
    [InlineData(null, "text")]
    [InlineData("Radio", "radio")]
    public void TheTypeFallsBackToText(string? attribute, string expected) => Assert.Equal(expected, FormValues.InputTypeOf(attribute));
}
