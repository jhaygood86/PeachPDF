using PeachBrackets.Dom;

namespace PeachBrackets.Tests;

/// <summary>The Popover API as the public DOM has it: the states, the events, the stacks, invokers and light dismiss.</summary>
public class DomPopoverTests
{
    private static Document Parse(string body) => Document.ParseHtmlUnsafe("<!DOCTYPE html><html><head></head><body>" + body + "</body></html>");

    private static List<string> Record(Document document, params Element[] targets)
    {
        var log = new List<string>();
        foreach (var target in targets)
        {
            foreach (var type in new[] { "beforetoggle", "toggle" })
            {
                target.AddEventListener(type, e =>
                {
                    var toggle = (ToggleEvent)e;
                    log.Add($"{target.Id}:{e.Type}:{toggle.OldState}>{toggle.NewState}");
                });
            }
        }

        return log;
    }

    private static void Press(Element target)
    {
        target.DispatchTrustedEvent(new MouseEvent("pointerdown", new EventInit { Bubbles = true }));
        target.DispatchTrustedEvent(new MouseEvent("pointerup", new EventInit { Bubbles = true }));
    }

    [Theory]
    [InlineData("popover", "auto")]
    [InlineData("popover=auto", "auto")]
    [InlineData("popover=HINT", "hint")]
    [InlineData("popover=manual", "manual")]
    [InlineData("popover=bogus", "manual")]
    [InlineData("", null)]
    public void TheAttributeNamesTheKind(string attribute, string? expected) =>
        Assert.Equal(expected, Parse($"<div id=a {attribute}></div>").GetElementById("a")!.Popover);

    [Fact]
    public void ShowingAndHidingFlipsTheStateAndSendsTheEventsInOrder()
    {
        var document = Parse("<div id=a popover></div>");
        var a = document.GetElementById("a")!;
        var log = Record(document, a);
        a.ShowPopover();
        Assert.True(a.PopoverOpen);
        Assert.Equal(["a:beforetoggle:closed>open"], log);
        document.Tasks.RunPending();
        a.HidePopover();
        Assert.False(a.PopoverOpen);
        document.Tasks.RunPending();
        Assert.Equal(["a:beforetoggle:closed>open", "a:toggle:closed>open", "a:beforetoggle:open>closed", "a:toggle:open>closed"], log);
    }

    [Fact]
    public void ABeforeToggleThatIsCanceledKeepsThePopoverHidden()
    {
        var document = Parse("<div id=a popover></div>");
        var a = document.GetElementById("a")!;
        a.AddEventListener("beforetoggle", e => e.PreventDefault());
        a.ShowPopover();
        Assert.False(a.PopoverOpen);
    }

    [Fact]
    public void ToggleEventsOfAQuickShowAndHideAreOneEventFromTheFirstStateToTheLast()
    {
        var document = Parse("<div id=a popover></div>");
        var a = document.GetElementById("a")!;
        var log = new List<string>();
        a.AddEventListener("toggle", e => log.Add(((ToggleEvent)e).OldState + ">" + ((ToggleEvent)e).NewState));
        a.ShowPopover();
        a.HidePopover();
        document.Tasks.RunPending();
        Assert.Equal(["closed>closed"], log);
    }

    [Fact]
    public void TheWrongStateThrowsOnlyForANonPopoverOrADisconnectedOne()
    {
        var document = Parse("<div id=a popover></div><p id=p></p>");
        var a = document.GetElementById("a")!;
        a.ShowPopover();
        a.ShowPopover();
        Assert.True(a.PopoverOpen);
        Assert.Equal(DomException.NotSupportedError, Assert.Throws<DomException>(() => document.GetElementById("p")!.ShowPopover()).Name);
        Assert.Equal(DomException.NotSupportedError, Assert.Throws<DomException>(() => document.GetElementById("p")!.HidePopover()).Name);
        var loose = document.CreateElement("div");
        loose.SetAttribute("popover", "");
        Assert.Equal(DomException.InvalidStateError, Assert.Throws<DomException>(() => loose.ShowPopover()).Name);
    }

    [Fact]
    public void TogglingReportsWhetherThePopoverIsShowing()
    {
        var a = Parse("<div id=a popover></div>").GetElementById("a")!;
        Assert.True(a.TogglePopover());
        Assert.False(a.TogglePopover());
        Assert.False(a.TogglePopover(force: false));
        Assert.True(a.TogglePopover(force: true));
        Assert.True(a.TogglePopover(force: true));
    }

    [Fact]
    public void ShowingAnAutoPopoverHidesTheOthersItIsNotInside()
    {
        var document = Parse("<div id=a popover><div id=inner popover></div></div><div id=b popover></div>");
        var (a, inner, b) = (document.GetElementById("a")!, document.GetElementById("inner")!, document.GetElementById("b")!);
        a.ShowPopover();
        inner.ShowPopover();
        Assert.True(a.PopoverOpen && inner.PopoverOpen);
        b.ShowPopover();
        Assert.False(a.PopoverOpen);
        Assert.False(inner.PopoverOpen);
        Assert.True(b.PopoverOpen);
    }

    [Fact]
    public void AManualPopoverStaysWhenAnAutoOneIsShown()
    {
        var document = Parse("<div id=m popover=manual></div><div id=a popover></div>");
        var (m, a) = (document.GetElementById("m")!, document.GetElementById("a")!);
        m.ShowPopover();
        a.ShowPopover();
        Assert.True(m.PopoverOpen && a.PopoverOpen);
    }

    [Fact]
    public void HidingAPopoverHidesTheOnesShownFromIt()
    {
        var document = Parse("<div id=a popover><div id=inner popover></div></div>");
        var (a, inner) = (document.GetElementById("a")!, document.GetElementById("inner")!);
        a.ShowPopover();
        inner.ShowPopover();
        a.HidePopover();
        Assert.False(inner.PopoverOpen);
    }

    [Fact]
    public void AChangeOfTheKindHidesAShowingPopover()
    {
        var document = Parse("<div id=a popover></div>");
        var a = document.GetElementById("a")!;
        var log = Record(document, a);
        a.ShowPopover();
        a.SetAttribute("popover", "manual");
        Assert.False(a.PopoverOpen);
        Assert.Contains("a:beforetoggle:open>closed", log);
        a.ShowPopover();
        a.RemoveAttribute("popover");
        Assert.False(a.PopoverOpen);
        a.SetAttribute("popover", "");
        a.ShowPopover();
        a.SetAttribute("popover", "AUTO");
        Assert.True(a.PopoverOpen);
    }

    [Fact]
    public void AnInvokerShowsHidesAndTogglesItsTarget()
    {
        var document = Parse("<button id=b type=button popovertarget=a></button><button id=s type=button popovertarget=a popovertargetaction=show></button><button id=h type=button popovertarget=a popovertargetaction=hide></button><div id=a popover></div>");
        var a = document.GetElementById("a")!;
        Element Click(string id)
        {
            var button = document.GetElementById(id)!;
            button.DispatchTrustedEvent(new MouseEvent("click", new EventInit { Bubbles = true, Cancelable = true }));
            return button;
        }

        Assert.Same(a, document.GetElementById("b")!.PopoverTargetElement);
        Assert.Equal("toggle", document.GetElementById("b")!.PopoverTargetAction);
        Click("b");
        Assert.True(a.PopoverOpen);
        Click("s");
        Assert.True(a.PopoverOpen);
        Click("b");
        Assert.False(a.PopoverOpen);
        Click("h");
        Assert.False(a.PopoverOpen);
    }

    [Fact]
    public void ABeforeToggleOfAnInvokerNamesItAsTheSource()
    {
        var document = Parse("<button id=b type=button popovertarget=a></button><div id=a popover></div>");
        var (a, button) = (document.GetElementById("a")!, document.GetElementById("b")!);
        Element? source = null;
        a.AddEventListener("beforetoggle", e => source = ((ToggleEvent)e).Source);
        button.DispatchTrustedEvent(new MouseEvent("click", new EventInit { Bubbles = true, Cancelable = true }));
        Assert.Same(button, source);
    }

    [Fact]
    public void ASubmitButtonInAFormDoesNotInvoke()
    {
        var document = Parse("<form><button id=b popovertarget=a></button></form><div id=a popover></div>");
        document.GetElementById("b")!.DispatchTrustedEvent(new MouseEvent("click", new EventInit { Bubbles = true, Cancelable = true }));
        Assert.False(document.GetElementById("a")!.PopoverOpen);
    }

    [Fact]
    public void ASetTargetElementNeedsToShareTheTree()
    {
        var document = Parse("<button id=b type=button></button><div id=a popover></div><div id=p></div>");
        var (b, a) = (document.GetElementById("b")!, document.GetElementById("a")!);
        b.PopoverTargetElement = a;
        Assert.Equal("", b.GetAttribute("popovertarget"));
        Assert.Same(a, b.PopoverTargetElement);
        b.PopoverTargetElement = document.GetElementById("p");
        Assert.Null(b.PopoverTargetElement);
        b.PopoverTargetElement = null;
        Assert.False(b.HasAttribute("popovertarget"));
    }

    [Fact]
    public void APressAndReleaseOutsideDismissesAnAutoPopoverButNotAManualOne()
    {
        var document = Parse("<div id=a popover></div><div id=m popover=manual></div><p id=out></p>");
        var (a, m) = (document.GetElementById("a")!, document.GetElementById("m")!);
        a.ShowPopover();
        m.ShowPopover();
        Press(a);
        Assert.True(a.PopoverOpen);
        Press(document.GetElementById("out")!);
        Assert.False(a.PopoverOpen);
        Assert.True(m.PopoverOpen);
    }

    [Fact]
    public void EscapeHidesTheTopmostAutoPopover()
    {
        var document = Parse("<div id=a popover></div><div id=b popover></div>");
        var (a, b) = (document.GetElementById("a")!, document.GetElementById("b")!);
        a.ShowPopover();
        b.ShowPopover();
        Assert.False(a.PopoverOpen);
        document.DispatchTrustedEvent(new KeyboardEvent("keydown", new EventInit { Bubbles = true, Cancelable = true }) { Key = "Escape" });
        Assert.False(b.PopoverOpen);
    }

    [Fact]
    public void AModalDialogCannotBeAPopover()
    {
        var document = Parse("<dialog id=d popover></dialog>");
        var d = document.GetElementById("d")!;
        d.ShowPopover();
        Assert.Throws<DomException>(() => d.ShowModal());
        d.HidePopover();
        d.ShowModal();
        Assert.Equal(DomException.InvalidStateError, Assert.Throws<DomException>(() => d.ShowPopover()).Name);
    }

    [Fact]
    public void ThePopoverIsFocusableOnlyWhileShowing()
    {
        var document = Parse("<div id=a popover><button id=x></button></div>");
        var (a, x) = (document.GetElementById("a")!, document.GetElementById("x")!);
        Assert.False(x.IsFocusable());
        a.ShowPopover();
        Assert.True(x.IsFocusable());
    }

    [Fact]
    public void AClonedPopoverIsNotShowing()
    {
        var a = Parse("<div id=a popover></div>").GetElementById("a")!;
        a.ShowPopover();
        Assert.False(((Element)a.CloneNode(true)).PopoverOpen);
    }
}

/// <summary>The task queue of a document.</summary>
public class DomTaskQueueTests
{
    [Fact]
    public void TasksRunInOrderWithAMicrotaskCheckpointAfterEach_AndTheOnesTheyQueueWaitForTheNextRun()
    {
        var document = Document.ParseHtmlUnsafe("<!DOCTYPE html><html><head></head><body></body></html>");
        var log = new List<string>();
        document.Tasks.Enqueue(() =>
        {
            log.Add("a");
            document.Microtasks.Enqueue(() => log.Add("micro"));
            document.Tasks.Enqueue(() => log.Add("later"));
        });
        document.Tasks.Enqueue(() => log.Add("b"));
        Assert.False(document.Tasks.IsEmpty);
        document.Tasks.RunPending();
        Assert.Equal(["a", "micro", "b"], log);
        document.Tasks.RunPending();
        Assert.Equal(["a", "micro", "b", "later"], log);
        Assert.True(document.Tasks.IsEmpty);
    }

    [Fact]
    public void TheSchedulerIsToldWhenTheQueueStartsToHoldTasks_AndAFailureIsThrownAfterTheRest()
    {
        var document = Document.ParseHtmlUnsafe("<!DOCTYPE html><html><head></head><body></body></html>");
        var scheduled = 0;
        document.Tasks.Scheduler = _ => scheduled++;
        var ran = false;
        document.Tasks.Enqueue(() => throw new InvalidOperationException("boom"));
        document.Tasks.Enqueue(() => ran = true);
        Assert.Equal(1, scheduled);
        Assert.Throws<InvalidOperationException>(document.Tasks.RunPending);
        Assert.True(ran);
    }
}
