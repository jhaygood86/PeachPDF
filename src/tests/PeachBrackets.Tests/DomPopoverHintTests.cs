using PeachBrackets.Dom;

namespace PeachBrackets.Tests;

/// <summary>Hint popovers beside auto ones, a popover shown while others are being hidden, invokers in a shadow tree and the kind taken off.</summary>
public class DomPopoverHintTests
{
    private static Document Parse(string body) => Document.ParseHtmlUnsafe("<!DOCTYPE html><html><head></head><body>" + body + "</body></html>");

    private static void Press(Element target)
    {
        target.DispatchTrustedEvent(new MouseEvent("pointerdown", new EventInit { Bubbles = true }));
        target.DispatchTrustedEvent(new MouseEvent("pointerup", new EventInit { Bubbles = true }));
    }

    private static void Click(Element target) =>
        target.DispatchTrustedEvent(new MouseEvent("click", new EventInit { Bubbles = true, Cancelable = true }));

    [Fact]
    public void AHintPopover_ReplacesTheHintBeforeIt_AndIsHiddenWhenAnAutoOneIsShown()
    {
        var document = Parse("<div id=a popover=hint></div><div id=b popover=hint></div><div id=c popover=auto></div>");
        var (a, b, c) = (document.GetElementById("a")!, document.GetElementById("b")!, document.GetElementById("c")!);

        a.ShowPopover();
        b.ShowPopover();
        Assert.False(a.PopoverOpen);
        Assert.True(b.PopoverOpen);

        c.ShowPopover();
        Assert.False(b.PopoverOpen);
        Assert.True(c.PopoverOpen);
    }

    [Fact]
    public void AHintShownAfterAnAutoPopover_ClosesItBecauseItIsNotItsAncestor()
    {
        var document = Parse("<div id=a popover=auto></div><div id=h popover=hint></div>");
        var (a, h) = (document.GetElementById("a")!, document.GetElementById("h")!);

        a.ShowPopover();
        h.ShowPopover();

        Assert.False(a.PopoverOpen);
        Assert.True(h.PopoverOpen);
    }

    [Fact]
    public void APressOutside_DismissesAHintAndAnAutoPopoverButNotOnesPressedInside()
    {
        var document = Parse("<button id=out>outside</button><div id=a popover=auto><button id=in>inside</button></div><div id=h popover=hint></div>");
        var (outside, a, inside, hint) = (document.GetElementById("out")!, document.GetElementById("a")!, document.GetElementById("in")!, document.GetElementById("h")!);

        a.ShowPopover();
        Press(inside);
        Assert.True(a.PopoverOpen);
        Press(outside);
        Assert.False(a.PopoverOpen);

        hint.ShowPopover();
        Press(outside);
        Assert.False(hint.PopoverOpen);
    }

    [Fact]
    public void AnInvokersTarget_CountsAsInsideWhileItIsOpen()
    {
        var document = Parse("<button id=i popovertarget=p>open</button><div id=p popover=auto>content</div><div id=q popover=auto></div>");
        var (invoker, target) = (document.GetElementById("i")!, document.GetElementById("p")!);

        target.ShowPopover();
        Press(invoker);
        Assert.True(target.PopoverOpen);
        var other = document.GetElementById("q")!;
        other.ShowPopover();
        Assert.True(other.PopoverOpen);
    }

    [Fact]
    public void ShowingAPopoverWhileOthersAreBeingHidden_IsRefused()
    {
        var document = Parse("<div id=a popover=manual></div><div id=b popover=manual></div>");
        var (a, b) = (document.GetElementById("a")!, document.GetElementById("b")!);
        DomException? refused = null;

        a.ShowPopover();
        a.AddEventListener("beforetoggle", e =>
        {
            if (((ToggleEvent)e).NewState == "closed")
                refused = Assert.Throws<DomException>(() => b.ShowPopover());
        });
        a.HidePopover();

        Assert.NotNull(refused);
        Assert.Equal(DomException.InvalidStateError, refused!.Name);
        Assert.False(b.PopoverOpen);
    }

    [Fact]
    public void TakingTheKindOff_RemovesTheAttributeAndHidesTheShowingPopover()
    {
        var document = Parse("<div id=a popover></div>");
        var a = document.GetElementById("a")!;

        a.ShowPopover();
        a.Popover = null;
        Assert.False(a.HasAttribute("popover"));
        Assert.False(a.PopoverOpen);
        a.Popover = "hint";
        Assert.Equal("hint", a.GetAttribute("popover"));
    }

    [Fact]
    public void AnInvokerInAShadowTree_NamesATargetOfTheSameTree()
    {
        var document = Parse("<div id=host></div>");
        var shadow = document.GetElementById("host")!.AttachShadow(new ShadowRootInit(ShadowRootMode.Open));
        shadow.InnerHtml = "<button id=i popovertarget=p>go</button><div id=p popover></div>";

        var invoker = shadow.GetElementById("i")!;
        var target = shadow.GetElementById("p")!;
        Click(invoker);

        Assert.True(target.PopoverOpen);
        Click(invoker);
        Assert.False(target.PopoverOpen);
    }
}
