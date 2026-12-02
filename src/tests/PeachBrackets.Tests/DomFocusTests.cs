using PeachBrackets.Dom;

namespace PeachBrackets.Tests;

/// <summary>Focus as the public DOM has it: what can take it, the events and their order, activeElement through shadow trees, and autofocus.</summary>
public class DomFocusTests
{
    private static Document Parse(string body) => Document.ParseHtmlUnsafe("<!DOCTYPE html><html><head></head><body>" + body + "</body></html>");

    [Fact]
    public void ALinkAButtonAndATabindexElement_TakeTheFocus_APlainDivDoesNot()
    {
        var document = Parse("<a id=a href=x></a><a id=n></a><button id=b></button><div id=d></div><div id=t tabindex=-1></div><input id=h type=hidden><input id=i>");

        Assert.True(document.GetElementById("a")!.IsFocusable());
        Assert.False(document.GetElementById("n")!.IsFocusable());
        Assert.True(document.GetElementById("b")!.IsFocusable());
        Assert.False(document.GetElementById("d")!.IsFocusable());
        Assert.True(document.GetElementById("t")!.IsFocusable());
        Assert.False(document.GetElementById("h")!.IsFocusable());
        Assert.True(document.GetElementById("i")!.IsFocusable());
    }

    [Fact]
    public void ADisabledControl_AHiddenOrInertAncestor_AndANonShowingPopover_BlockTheFocus()
    {
        var document = Parse("<button id=a disabled></button><fieldset disabled><legend><button id=l></button></legend><button id=f></button></fieldset><div hidden><button id=h></button></div><div inert><button id=n></button></div><div popover><button id=p></button></div>");

        Assert.False(document.GetElementById("a")!.IsFocusable());
        Assert.True(document.GetElementById("l")!.IsFocusable());
        Assert.False(document.GetElementById("f")!.IsFocusable());
        Assert.False(document.GetElementById("h")!.IsFocusable());
        Assert.False(document.GetElementById("n")!.IsFocusable());
        Assert.False(document.GetElementById("p")!.IsFocusable());
    }

    [Fact]
    public void FocusMovesIt_AndTheEventsGoBlurFocusoutFocusFocusin_WithTheOtherAsRelatedTarget()
    {
        var document = Parse("<button id=a></button><button id=b></button>");
        var a = document.GetElementById("a")!;
        var b = document.GetElementById("b")!;
        var log = new List<string>();
        foreach (var (name, element) in new[] { ("a", a), ("b", b) })
        {
            foreach (var type in new[] { "focus", "blur", "focusin", "focusout" })
            {
                element.AddEventListener(type, e => log.Add($"{name}:{type}:{(e as FocusEvent)?.RelatedTarget switch { null => "-", Element related => related.Id, _ => "?" }}:{e.IsTrusted}"));
            }
        }

        a.Focus();
        b.Focus();
        b.Blur();

        Assert.Equal(["a:focus:-:True", "a:focusin:-:True", "a:blur:b:True", "a:focusout:b:True", "b:focus:a:True", "b:focusin:a:True", "b:blur:-:True", "b:focusout:-:True"], log);
        Assert.Null(document.FocusedElement);
        Assert.Same(document.Body, document.ActiveElement);
    }

    [Fact]
    public void AnElementTakenOutOfTheTree_NoLongerHasTheFocus()
    {
        var document = Parse("<div id=h><button id=a></button></div>");
        var a = document.GetElementById("a")!;
        a.Focus();
        Assert.Same(a, document.ActiveElement);

        document.GetElementById("h")!.RemoveChild(a);

        Assert.Null(document.FocusedElement);
        Assert.Same(document.Body, document.ActiveElement);
    }

    [Fact]
    public void ActiveElement_IsTheHostOutsideAShadowTree_AndTheElementInside()
    {
        var document = Parse("<div id=h></div>");
        var host = document.GetElementById("h")!;
        var root = host.AttachShadow(new ShadowRootInit(ShadowRootMode.Open));
        root.InnerHtml = "<button id=in></button>";
        var inner = root.QuerySelector("button")!;

        inner.Focus();

        Assert.Same(host, document.ActiveElement);
        Assert.Same(inner, root.ActiveElement);
    }

    [Fact]
    public void Autofocus_GivesTheFocusToTheFirstElementThatCanTakeIt_UnlessOneHasIt()
    {
        var document = Parse("<div autofocus></div><button id=first autofocus></button><button id=second autofocus></button>");
        document.RunAutofocus();
        Assert.Equal("first", document.ActiveElement!.Id);

        document.GetElementById("second")!.Focus();
        document.RunAutofocus();
        Assert.Equal("second", document.ActiveElement!.Id);
    }
}
