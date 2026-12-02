using PeachBrackets.Dom;

namespace PeachBrackets.Tests;

/// <summary>The value, checkedness and selectedness of form controls as the public DOM has them.</summary>
public class DomFormStateTests
{
    private static Document Parse(string body) => Document.ParseHtmlUnsafe("<!DOCTYPE html><html><head></head><body>" + body + "</body></html>");

    [Fact]
    public void AnInputsValueStartsAtTheAttribute_AndAWriteSticks()
    {
        var input = Parse("<input id=i value=abc>").GetElementById("i")!;
        Assert.Equal("abc", input.Value);
        input.SetAttribute("value", "def");
        Assert.Equal("def", input.Value);
        input.Value = "typed";
        input.SetAttribute("value", "again");
        Assert.Equal("typed", input.Value);
        Assert.Equal("again", input.DefaultValue);
    }

    [Fact]
    public void ANumberInputSanitizes_AndGivesItsNumber()
    {
        var input = Parse("<input id=i type=number>").GetElementById("i")!;
        input.Value = "x";
        Assert.Equal(string.Empty, input.Value);
        Assert.True(double.IsNaN(input.ValueAsNumber));
        input.ValueAsNumber = 2.5;
        Assert.Equal("2.5", input.Value);
    }

    [Fact]
    public void ARangeClampsAndSnaps()
    {
        var input = Parse("<input id=i type=range min=0 max=10 step=2>").GetElementById("i")!;
        Assert.Equal("5", input.Value);
        input.Value = "99";
        Assert.Equal("10", input.Value);
        input.Value = "3";
        Assert.Equal("4", input.Value);
    }

    [Fact]
    public void ChangingTheTypeCarriesTheValueToTheAttribute()
    {
        var input = Parse("<input id=i>").GetElementById("i")!;
        input.Value = "hello";
        input.SetAttribute("type", "checkbox");
        Assert.Equal("hello", input.GetAttribute("value"));
        input.SetAttribute("type", "text");
        Assert.Equal("hello", input.Value);
    }

    [Fact]
    public void ACheckedRadioUnchecksItsGroup()
    {
        var document = Parse("<form><input id=a type=radio name=g checked><input id=b type=radio name=g></form><input id=c type=radio name=g>");
        var a = document.GetElementById("a")!;
        var b = document.GetElementById("b")!;
        Assert.True(a.Checked);
        b.Checked = true;
        Assert.False(a.Checked);
        document.GetElementById("c")!.Checked = true;
        Assert.True(b.Checked);
    }

    [Fact]
    public void ATextareaHasItsContentAsDefault()
    {
        var area = Parse("<textarea id=t>a\r\nb</textarea>").GetElementById("t")!;
        Assert.Equal("a\nb", area.Value);
        area.Value = "x\r\ny";
        Assert.Equal("x\ny", area.Value);
        Assert.Equal("a\nb", area.DefaultValue);
    }

    [Fact]
    public void ASelectPicksItsOptions()
    {
        var document = Parse("<select id=s><option value=a>A</option><optgroup><option selected>B  b</option></optgroup><option value=c disabled>C</option></select>");
        var select = document.GetElementById("s")!;
        Assert.Equal(3, select.Options.Count);
        Assert.Equal(1, select.SelectedIndex);
        Assert.Equal("B b", select.Value);
        select.Value = "c";
        Assert.Equal(2, select.SelectedIndex);
        select.SelectedIndex = 0;
        Assert.False(select.Options[1].Selected);
        select.Options[1].Selected = true;
        Assert.Equal(1, select.SelectedIndex);
        Assert.Equal(1, select.Options[1].OptionIndex);
    }

    [Fact]
    public void ADropDownWithNoneSelectedSelectsTheFirstEnabledOption()
    {
        var select = Parse("<select id=s><option disabled>x</option><option>y</option></select>").GetElementById("s")!;
        Assert.Equal(1, select.SelectedIndex);
    }

    [Fact]
    public void AFileInputAcceptsOnlyTheEmptyValue()
    {
        var input = Parse("<input id=i type=file>").GetElementById("i")!;
        input.Value = string.Empty;
        Assert.Equal(DomException.InvalidStateError, Assert.Throws<DomException>(() => input.Value = "x").Name);
    }
}
