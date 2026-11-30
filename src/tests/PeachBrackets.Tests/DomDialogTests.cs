using PeachBrackets.Dom;

namespace PeachBrackets.Tests;

/// <summary>The dialog element as the public DOM has it: show, showModal, close, requestClose and returnValue, with the focus and the close and cancel events.</summary>
public class DomDialogTests
{
    private static Document Parse(string body) => Document.ParseHtmlUnsafe("<!DOCTYPE html><html><head></head><body>" + body + "</body></html>");

    [Fact]
    public void Show_OpensItWithoutMakingItModal_AndMovesTheFocusIn()
    {
        var document = Parse("<button id=before></button><dialog id=d><button id=in></button></dialog>");
        var dialog = document.GetElementById("d")!;
        document.GetElementById("before")!.Focus();

        dialog.Show();

        Assert.True(dialog.HasAttribute("open"));
        Assert.False(dialog.IsModalDialog);
        Assert.Equal("in", document.ActiveElement!.Id);
        Assert.Throws<DomException>(() => document.GetElementById("in")!.ShowModal());
    }

    [Fact]
    public void ShowModal_MakesItModal_RefusesWhatCannotBe_AndCloseGivesTheFocusBack()
    {
        var document = Parse("<button id=before></button><dialog id=d><button id=in autofocus></button><button id=x></button></dialog><dialog id=off></dialog>");
        var dialog = document.GetElementById("d")!;
        document.GetElementById("before")!.Focus();

        dialog.ShowModal();
        dialog.ShowModal();

        Assert.True(dialog.IsModalDialog);
        Assert.Equal("in", document.ActiveElement!.Id);
        Assert.Equal(DomException.InvalidStateError, Assert.Throws<DomException>(() => dialog.Show()).Name);

        dialog.Close("done");
        Assert.False(dialog.HasAttribute("open"));
        Assert.False(dialog.IsModalDialog);
        Assert.Equal("done", dialog.ReturnValue);
        Assert.Equal("before", document.ActiveElement!.Id);

        var detached = document.CreateElement("dialog");
        Assert.Equal(DomException.InvalidStateError, Assert.Throws<DomException>(() => detached.ShowModal()).Name);
    }

    [Fact]
    public void Close_FiresCloseOnceAfterTheCodeThatClosedIt_AndANoopOnAClosedDialogFiresNothing()
    {
        var document = Parse("<dialog id=d open></dialog>");
        var dialog = document.GetElementById("d")!;
        var log = new List<string>();
        dialog.AddEventListener("close", e => log.Add("close:" + e.Bubbles));

        dialog.Close();
        dialog.Close();
        Assert.Empty(log);
        document.Microtasks.PerformCheckpoint();

        Assert.Equal(["close:False"], log);
        Assert.Equal(string.Empty, dialog.ReturnValue);
    }

    [Fact]
    public void RequestClose_SendsCancel_AndClosesUnlessAListenerCancelsIt()
    {
        var document = Parse("<dialog id=a open></dialog><dialog id=b open></dialog>");
        var a = document.GetElementById("a")!;
        var b = document.GetElementById("b")!;
        b.AddEventListener("cancel", e => e.PreventDefault());

        a.RequestClose("x");
        b.RequestClose("y");

        Assert.False(a.HasAttribute("open"));
        Assert.Equal("x", a.ReturnValue);
        Assert.True(b.HasAttribute("open"));
        Assert.Equal(string.Empty, b.ReturnValue);
    }

    [Fact]
    public void ADialogMethodOnAnotherElement_IsRefused()
    {
        var document = Parse("<div id=d></div>");

        Assert.Equal(DomException.NotSupportedError, Assert.Throws<DomException>(() => document.GetElementById("d")!.Show()).Name);
    }
}
