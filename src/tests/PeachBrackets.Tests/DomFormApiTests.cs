using PeachBrackets.Dom;

namespace PeachBrackets.Tests;

/// <summary>The form controls of the public DOM: values of each kind of control, numbers and steps, radio groups, select options and validity.</summary>
public class DomFormApiTests
{
    private static Document Parse(string body) => Document.ParseHtmlUnsafe("<!DOCTYPE html><html><head></head><body>" + body + "</body></html>");

    [Fact]
    public void AnInputValue_FollowsItsType()
    {
        var document = Parse("<input id=f type=file value=ignored><input id=b type=button value=Go><input id=c type=checkbox><input id=c2 type=checkbox value=yes><input id=t value=hello>");

        Assert.Equal(string.Empty, document.GetElementById("f")!.Value);
        Assert.Equal("Go", document.GetElementById("b")!.Value);
        Assert.Equal("on", document.GetElementById("c")!.Value);
        Assert.Equal("yes", document.GetElementById("c2")!.Value);
        Assert.Equal("hello", document.GetElementById("t")!.Value);

        document.GetElementById("b")!.Value = "Stop";
        Assert.Equal("Stop", document.GetElementById("b")!.GetAttribute("value"));
        document.GetElementById("f")!.Value = string.Empty;
        Assert.Equal(DomException.InvalidStateError, Assert.Throws<DomException>(() => document.GetElementById("f")!.Value = "C:\\a.txt").Name);
    }

    [Fact]
    public void TheValueOfOtherElements_IsTheValueAttributeOrRefused()
    {
        var document = Parse("<button id=b value=1></button><data id=d value=2></data><meter id=m value=0.5></meter><progress id=p></progress><div id=x></div><ul><li id=l value=3></li></ul>");

        Assert.Equal("1", document.GetElementById("b")!.Value);
        Assert.Equal("2", document.GetElementById("d")!.Value);
        Assert.Equal("0.5", document.GetElementById("m")!.Value);
        Assert.Equal(string.Empty, document.GetElementById("p")!.Value);
        Assert.Equal("3", document.GetElementById("l")!.Value);

        document.GetElementById("d")!.Value = "9";
        document.GetElementById("p")!.Value = "4";
        document.GetElementById("l")!.Value = "5";
        Assert.Equal("9", document.GetElementById("d")!.GetAttribute("value"));
        Assert.Equal("4", document.GetElementById("p")!.GetAttribute("value"));
        Assert.Equal("5", document.GetElementById("l")!.GetAttribute("value"));

        Assert.Equal(DomException.NotSupportedError, Assert.Throws<DomException>(() => _ = document.GetElementById("x")!.Value).Name);
        Assert.Equal(DomException.NotSupportedError, Assert.Throws<DomException>(() => document.GetElementById("x")!.Value = "no").Name);
    }

    [Fact]
    public void ARangeInput_ClampsAndSnapsItsValueToTheStep()
    {
        var document = Parse("<input id=a type=range min=0 max=10 step=3 value=20><input id=b type=range min=1 max=9 step=4 value=0><input id=c type=range min=10 max=0><input id=d type=range min=0 max=100 step=any value=33.3>");

        Assert.Equal("9", document.GetElementById("a")!.Value);
        Assert.Equal("1", document.GetElementById("b")!.Value);
        Assert.Equal("10", document.GetElementById("c")!.Value);
        Assert.Equal("33.3", document.GetElementById("d")!.Value);

        var range = document.GetElementById("a")!;
        range.Value = "not a number";
        Assert.Equal("5", range.Value);
        range.Value = "7";
        Assert.Equal("6", range.Value);
    }

    [Fact]
    public void ValueAsNumber_ReadsAndWritesTheNumberOfTheValue()
    {
        var document = Parse("<input id=n type=number value=4><input id=d type=date><input id=m type=month><input id=w type=week><input id=t type=time><input id=l type=datetime-local><input id=x type=text>");
        var number = document.GetElementById("n")!;

        Assert.Equal(4, number.ValueAsNumber);
        number.ValueAsNumber = 7.5;
        Assert.Equal("7.5", number.Value);
        number.ValueAsNumber = double.NaN;
        Assert.Equal(string.Empty, number.Value);
        Assert.True(double.IsNaN(number.ValueAsNumber));
        Assert.Throws<ArgumentOutOfRangeException>(() => number.ValueAsNumber = double.PositiveInfinity);

        var date = document.GetElementById("d")!;
        date.ValueAsNumber = 86400000;
        Assert.Equal("1970-01-02", date.Value);
        Assert.Equal(86400000, date.ValueAsNumber);

        Assert.True(double.IsNaN(document.GetElementById("x")!.ValueAsNumber));
        Assert.Equal(DomException.InvalidStateError, Assert.Throws<DomException>(() => document.GetElementById("x")!.ValueAsNumber = 1).Name);
    }

    [Fact]
    public void StepUpAndStepDown_MoveByTheStepOfEachType()
    {
        var document = Parse("<input id=n type=number value=1 step=2><input id=d type=date value=2020-01-01><input id=m type=month value=2020-01><input id=w type=week value=2020-W01><input id=t type=time value=10:00><input id=l type=datetime-local value=2020-01-01T10:00><input id=a type=number step=any value=1><input id=x type=text>");

        var number = document.GetElementById("n")!;
        number.StepUp();
        Assert.Equal("3", number.Value);
        number.StepDown(2);
        Assert.Equal("-1", number.Value);

        var date = document.GetElementById("d")!;
        date.StepUp(3);
        Assert.Equal("2020-01-04", date.Value);

        var month = document.GetElementById("m")!;
        month.StepUp(2);
        Assert.Equal("2020-03", month.Value);

        var week = document.GetElementById("w")!;
        week.StepUp();
        Assert.Equal("2020-W02", week.Value);

        var time = document.GetElementById("t")!;
        time.StepUp();
        Assert.Equal("10:01", time.Value);

        var local = document.GetElementById("l")!;
        local.StepDown();
        Assert.Equal("2020-01-01T09:59", local.Value);

        Assert.Equal(DomException.InvalidStateError, Assert.Throws<DomException>(() => document.GetElementById("a")!.StepUp()).Name);
        Assert.Equal(DomException.InvalidStateError, Assert.Throws<DomException>(() => document.GetElementById("x")!.StepUp()).Name);
    }

    [Fact]
    public void ACheckbox_IsCheckedByItsAttributeUntilTheStateIsSet()
    {
        var document = Parse("<input id=c type=checkbox checked><input id=d type=checkbox>");
        var checkbox = document.GetElementById("c")!;

        Assert.True(checkbox.DefaultChecked);
        Assert.True(checkbox.Checked);
        checkbox.Checked = false;
        Assert.False(checkbox.Checked);
        Assert.True(checkbox.DefaultChecked);

        var other = document.GetElementById("d")!;
        other.DefaultChecked = true;
        Assert.True(other.HasAttribute("checked"));
        other.DefaultChecked = false;
        Assert.False(other.HasAttribute("checked"));
    }

    [Fact]
    public void ARadioGroup_IsTheOtherRadiosOfTheSameNameAndFormInTreeOrder()
    {
        var document = Parse("<form id=f><input id=a type=radio name=g><input id=b type=radio name=g><input id=c type=radio name=other><input id=d type=checkbox name=g></form><input id=e type=radio name=g><input id=u type=radio>");

        Assert.Equal(["b"], document.GetElementById("a")!.RadioGroup().Select(each => each.Id));
        Assert.Empty(document.GetElementById("e")!.RadioGroup());
        Assert.Empty(document.GetElementById("u")!.RadioGroup());
        Assert.Empty(document.GetElementById("d")!.RadioGroup());

        var fragment = document.CreateDocumentFragment();
        var one = document.CreateElement("input");
        one.SetAttribute("type", "radio");
        one.SetAttribute("name", "z");
        var two = (Element)one.CloneNode();
        fragment.AppendChild(one);
        fragment.AppendChild(two);
        Assert.Single(one.RadioGroup());

        var wrapper = document.CreateElement("div");
        var third = (Element)one.CloneNode();
        var fourth = (Element)one.CloneNode();
        wrapper.AppendChild(third);
        wrapper.AppendChild(fourth);
        Assert.Single(third.RadioGroup());
    }

    [Fact]
    public void ASelect_ReportsItsOptionsAndOnlyItsOwn()
    {
        var document = Parse("<select id=s><option id=a value=1>A  b</option><optgroup><option id=b selected>B</option></optgroup></select><option id=o>Lone</option><div id=d></div>");
        var select = document.GetElementById("s")!;

        Assert.Equal(["a", "b"], select.Options.Select(each => each.Id));
        Assert.Equal(["b"], select.SelectedOptions.Select(each => each.Id));
        Assert.Empty(document.GetElementById("d")!.Options);
        Assert.Empty(document.GetElementById("d")!.SelectedOptions);
        Assert.Equal("A b", document.GetElementById("a")!.OptionLabelText);
        Assert.Equal(string.Empty, document.GetElementById("d")!.OptionLabelText);
        Assert.Equal("Lone", document.GetElementById("o")!.Value);
        Assert.Equal(0, document.GetElementById("o")!.OptionIndex);

        select.Value = "1";
        Assert.Equal(["a"], select.SelectedOptions.Select(each => each.Id));
    }

    [Fact]
    public void ASelectWithSeveralPicked_ShowsTheLastWhenItIsNotMultiple()
    {
        var document = Parse("<select id=s><option id=a selected>A</option><option id=b selected>B</option></select><select id=m multiple><option id=c selected>C</option><option id=d selected>D</option></select>");

        Assert.Equal(["b"], document.GetElementById("s")!.SelectedOptions.Select(each => each.Id));
        Assert.Equal(["c", "d"], document.GetElementById("m")!.SelectedOptions.Select(each => each.Id));
    }

    [Fact]
    public void Validity_ReportsWhatIsWrongWithEachControl()
    {
        var document = Parse(
            "<form id=f>" +
            "<input id=r type=checkbox required>" +
            "<input id=g1 type=radio name=g required><input id=g2 type=radio name=g required>" +
            "<input id=file type=file required>" +
            "<input id=u type=url value=notaurl>" +
            "<input id=n type=number min=1 max=3 value=7>" +
            "<input id=s type=text minlength=5 maxlength=3 value=abcd>" +
            "<select id=sel required><option value=''>pick</option><option value=1>one</option></select>" +
            "<button id=reset type=reset></button><button id=plain type=button></button><button id=submit></button>" +
            "</form>");

        Assert.False(document.GetElementById("r")!.Validity.Valid);
        Assert.True(document.GetElementById("r")!.Validity.ValueMissing);
        Assert.True(document.GetElementById("g1")!.Validity.ValueMissing);
        document.GetElementById("g2")!.Checked = true;
        Assert.False(document.GetElementById("g1")!.Validity.ValueMissing);
        Assert.True(document.GetElementById("file")!.Validity.ValueMissing);
        Assert.True(document.GetElementById("u")!.Validity.TypeMismatch);
        Assert.True(document.GetElementById("n")!.Validity.RangeOverflow);
        Assert.False(document.GetElementById("n")!.Validity.RangeUnderflow);
        Assert.False(document.GetElementById("s")!.Validity.BadInput);
        Assert.True(document.GetElementById("sel")!.Validity.ValueMissing);
        Assert.False(document.GetElementById("f")!.CheckValidity());
        Assert.False(document.GetElementById("f")!.ReportValidity());
        Assert.False(document.GetElementById("reset")!.WillValidate);
        Assert.False(document.GetElementById("plain")!.WillValidate);
        Assert.True(document.GetElementById("submit")!.WillValidate);
    }

    [Fact]
    public void AnInvertedRange_IsBothUnderflowAndOverflow_AndLengthsAreChecked()
    {
        var document = Parse("<input id=n type=number min=5 max=1 value=3><input id=t type=text minlength=3 value=ab><input id=u type=text maxlength=2 value=abc>");
        var inverted = document.GetElementById("n")!.Validity;

        Assert.True(inverted.RangeUnderflow);
        Assert.True(inverted.RangeOverflow);
        Assert.False(document.GetElementById("t")!.Validity.TooShort);
        Assert.False(document.GetElementById("u")!.Validity.TooLong);
    }

    [Fact]
    public void ACustomValidityMessage_MakesTheControlInvalid()
    {
        var document = Parse("<input id=a value=x>");
        var input = document.GetElementById("a")!;

        input.SetCustomValidity("nope");
        Assert.True(input.Validity.CustomError);
        Assert.Equal("nope", input.ValidationMessage);
        input.SetCustomValidity(string.Empty);
        Assert.True(input.Validity.Valid);
    }

    [Fact]
    public void ADisabledOrReadOnlyField_IsNotWrittenAndAPlaceholderShowsOnlyWhenEmpty()
    {
        var document = Parse("<input id=a placeholder=p><input id=b placeholder=p value=v><input id=c type=hidden placeholder=p><input id=d type=checkbox placeholder=p><textarea id=e placeholder=p></textarea><input id=f type=number placeholder=p><input id=g type=color placeholder=p><div id=h placeholder=p></div>");

        Assert.NotNull(document.QuerySelector("#a:placeholder-shown"));
        Assert.Null(document.QuerySelector("#b:placeholder-shown"));
        Assert.Null(document.QuerySelector("#c:placeholder-shown"));
        Assert.Null(document.QuerySelector("#d:placeholder-shown"));
        Assert.NotNull(document.QuerySelector("#e:placeholder-shown"));
        Assert.NotNull(document.QuerySelector("#f:placeholder-shown"));
        Assert.Null(document.QuerySelector("#g:placeholder-shown"));
        Assert.Null(document.QuerySelector("#h:placeholder-shown"));
    }

    [Fact]
    public void ClickingASubmitButtonRaisesFormSubmittedWithTheEntriesOfTheForm()
    {
        var document = Parse("<form id=f><input name=a value='1 2'><input type=checkbox name=c checked><input type=checkbox name=d><textarea name=t>x</textarea><input name=off disabled value=z><input type=submit id=go name=go value=Go><button name=other value=2></button></form>");
        var seen = new List<(string Form, string? Submitter, string Entries)>();
        document.FormSubmitted += (form, submitter) => seen.Add((form.Id, submitter?.Id, string.Join('&', form.ConstructEntryList(submitter).Select(e => e.Key + "=" + e.Value))));

        document.GetElementById("go")!.DispatchTrustedEvent(new MouseEvent("click", new EventInit { Bubbles = true, Cancelable = true }));

        Assert.Equal([("f", "go", "a=1 2&c=on&t=x&go=Go")], seen);
    }

    [Fact]
    public void ACanceledSubmitEventOrAnInvalidControlStopsRequestSubmit_ButSubmitSkipsBoth()
    {
        var document = Parse("<form id=a></form><form id=b><input required name=r></form><form id=c novalidate><input required name=r></form>");
        var count = 0;
        document.FormSubmitted += (_, _) => count++;
        document.GetElementById("a")!.AddEventListener("submit", e => e.PreventDefault());

        document.GetElementById("a")!.RequestSubmit();
        document.GetElementById("b")!.RequestSubmit();
        Assert.Equal(0, count);

        document.GetElementById("c")!.RequestSubmit();
        document.GetElementById("b")!.Submit();
        Assert.Equal(2, count);
    }
}
