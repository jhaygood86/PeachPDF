using PeachBrackets.Dom;

namespace PeachBrackets.Tests;

/// <summary>The text selection of text controls as the public DOM has it.</summary>
public class DomTextSelectionTests
{
    private static Document Parse(string body) => Document.ParseHtmlUnsafe("<!DOCTYPE html><html><head></head><body>" + body + "</body></html>");

    [Fact]
    public void ASelectionStartsAtTheBeginning_AndAValueWriteMovesItToTheEnd()
    {
        var input = Parse("<input id=i value=hello>").GetElementById("i")!;
        Assert.Equal(0, input.SelectionStart);
        Assert.Equal(0, input.SelectionEnd);
        input.Value = "abc";
        Assert.Equal(3, input.SelectionStart);
        Assert.Equal(3, input.SelectionEnd);
    }

    [Fact]
    public void ARangeIsHeldToTheText()
    {
        var input = Parse("<input id=i value=hello>").GetElementById("i")!;
        input.SetSelectionRange(1, 99, "backward");
        Assert.Equal(1, input.SelectionStart);
        Assert.Equal(5, input.SelectionEnd);
        Assert.Equal("backward", input.SelectionDirection);
        input.SelectionStart = 7;
        Assert.Equal(5, input.SelectionStart);
    }

    [Fact]
    public void ATypeWithNoSelectionHasNullAndThrowsOnSet()
    {
        var input = Parse("<input id=i type=number>").GetElementById("i")!;
        Assert.Null(input.SelectionStart);
        Assert.Throws<DomException>(() => input.SetSelectionRange(0, 0));
        input.SelectText();
    }

    [Fact]
    public void SetRangeTextReplacesAndMovesTheSelection()
    {
        var area = Parse("<textarea id=t>hello world</textarea>").GetElementById("t")!;
        area.SetSelectionRange(6, 11);
        area.SetRangeText("there", 6, 11, SelectionMode.Select);
        Assert.Equal("hello there", area.Value);
        Assert.Equal(6, area.SelectionStart);
        Assert.Equal(11, area.SelectionEnd);
        area.SetRangeText("X", 0, 5, SelectionMode.End);
        Assert.Equal("X there", area.Value);
        Assert.Equal(1, area.SelectionStart);
        Assert.Throws<DomException>(() => area.SetRangeText("a", 3, 1));
    }

    [Fact]
    public void ChangingTheSelectionQueuesASelectEvent()
    {
        var document = Parse("<input id=i value=hello>");
        var input = document.GetElementById("i")!;
        var seen = 0;
        input.AddEventListener("select", _ => seen++);
        input.SelectText();
        Assert.Equal(0, seen);
        document.Microtasks.PerformCheckpoint();
        Assert.Equal(1, seen);
        input.SelectText();
        document.Microtasks.PerformCheckpoint();
        Assert.Equal(1, seen);
    }

    [Fact]
    public void ACloneStartsWithNoSelection_ButKeepsTheValue()
    {
        var input = Parse("<input id=i value=hello>").GetElementById("i")!;
        input.SetSelectionRange(1, 3);
        var clone = (Element)input.CloneNode(true);
        Assert.Equal("hello", clone.Value);
        Assert.Equal(0, clone.SelectionStart);
        Assert.Equal(0, clone.SelectionEnd);
    }

    [Fact]
    public void AValueWrittenToATypeWithNoCursorLeavesTheSelectionAlone()
    {
        var input = Parse("<input id=i type=email>").GetElementById("i")!;
        input.Value = "abcdef";
        input.SetAttribute("type", "text");
        Assert.Equal(0, input.SelectionStart);
    }
}
