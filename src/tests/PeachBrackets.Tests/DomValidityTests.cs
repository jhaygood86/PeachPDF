using PeachBrackets.Dom;

namespace PeachBrackets.Tests;

/// <summary>Constraint validation as the public DOM has it.</summary>
public class DomValidityTests
{
    private static Document Parse(string body) => Document.ParseHtmlUnsafe("<!DOCTYPE html><html><head></head><body>" + body + "</body></html>");

    [Fact]
    public void ARequiredEmptyInputIsMissingItsValue()
    {
        var input = Parse("<input id=i required>").GetElementById("i")!;
        Assert.True(input.Validity.ValueMissing);
        Assert.False(input.Validity.Valid);
        Assert.Equal("Please fill out this field.", input.ValidationMessage);
        input.Value = "x";
        Assert.True(input.Validity.Valid);
    }

    [Fact]
    public void ACustomMessageIsAnError_UntilItIsCleared()
    {
        var input = Parse("<input id=i>").GetElementById("i")!;
        input.SetCustomValidity("no");
        Assert.True(input.Validity.CustomError);
        Assert.Equal("no", input.ValidationMessage);
        input.SetCustomValidity(string.Empty);
        Assert.True(input.Validity.Valid);
    }

    [Fact]
    public void TypeRangeAndStepMismatchesAreFound()
    {
        var document = Parse("<input id=e type=email value=nope><input id=n type=number min=1 max=5 step=2 value=8><input id=s type=number step=2 min=0 value=3>");
        Assert.True(document.GetElementById("e")!.Validity.TypeMismatch);
        var number = document.GetElementById("n")!;
        Assert.True(number.Validity.RangeOverflow);
        Assert.False(number.Validity.RangeUnderflow);
        Assert.True(document.GetElementById("s")!.Validity.StepMismatch);
    }

    [Fact]
    public void APatternMustMatchTheWholeValue()
    {
        var input = Parse("<input id=i pattern=\"[a-z]+\" value=abc1>").GetElementById("i")!;
        Assert.True(input.Validity.PatternMismatch);
        input.Value = "abc";
        Assert.False(input.Validity.PatternMismatch);
    }

    [Fact]
    public void ADisabledOrHiddenControlIsNotValidated()
    {
        var document = Parse("<input id=a required disabled><input id=b type=hidden required><fieldset disabled><input id=c required></fieldset>");
        Assert.False(document.GetElementById("a")!.WillValidate);
        Assert.False(document.GetElementById("b")!.WillValidate);
        Assert.False(document.GetElementById("c")!.WillValidate);
        Assert.True(document.GetElementById("a")!.CheckValidity());
    }

    [Fact]
    public void CheckingAnInvalidControlSendsACancelableInvalidEvent()
    {
        var document = Parse("<form id=f><input id=i required></form>");
        var input = document.GetElementById("i")!;
        var seen = 0;
        input.AddEventListener("invalid", _ => seen++);
        Assert.False(input.CheckValidity());
        Assert.False(document.GetElementById("f")!.CheckValidity());
        Assert.Equal(2, seen);
    }

    [Fact]
    public void StepUpAndDownMoveByTheStep()
    {
        var input = Parse("<input id=i type=number step=2 min=0 max=10 value=3>").GetElementById("i")!;
        input.StepUp();
        Assert.Equal("4", input.Value);
        input.StepUp(10);
        Assert.Equal("10", input.Value);
        input.StepDown(2);
        Assert.Equal("6", input.Value);
        Assert.Throws<DomException>(() => Parse("<input id=t type=text>").GetElementById("t")!.StepUp());
    }
}
