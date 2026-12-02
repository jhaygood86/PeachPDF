using PeachBrackets.Dom;

namespace PeachBrackets.Tests;

/// <summary>Event interfaces made by name, the legacy returnValue, checkboxes whose click is canceled, listeners that throw, and what a disabled control does when clicked.</summary>
public class DomEventsInterfacesTests
{
    private static Document Parse(string body) => Document.ParseHtmlUnsafe("<!DOCTYPE html><html><head></head><body>" + body + "</body></html>");

    private static void Click(Element target) =>
        target.DispatchTrustedEvent(new MouseEvent("click", new EventInit { Bubbles = true, Cancelable = true }));

    [Theory]
    [InlineData("Event", typeof(Event))]
    [InlineData("events", typeof(Event))]
    [InlineData("HTMLEvents", typeof(Event))]
    [InlineData("CustomEvent", typeof(CustomEvent))]
    [InlineData("UIEvent", typeof(UIEvent))]
    [InlineData("uievents", typeof(UIEvent))]
    [InlineData("MouseEvent", typeof(MouseEvent))]
    [InlineData("MouseEvents", typeof(MouseEvent))]
    [InlineData("KeyboardEvent", typeof(KeyboardEvent))]
    [InlineData("FocusEvent", typeof(FocusEvent))]
    public void CreateEvent_MakesTheInterfaceByItsLegacyName(string name, Type expected) =>
        Assert.IsType(expected, Parse(string.Empty).CreateEvent(name));

    [Fact]
    public void CreateEvent_RefusesAnInterfaceTheDocumentDoesNotKnow()
    {
        var document = Parse(string.Empty);

        Assert.Equal(DomException.NotSupportedError, Assert.Throws<DomException>(() => document.CreateEvent("TouchEvent")).Name);
        Assert.Throws<ArgumentNullException>(() => document.CreateEvent(null!));
    }

    [Fact]
    public void ReturnValue_IsFalseOnceTheDefaultIsPrevented_AndSettingItFalsePreventsIt()
    {
        var document = Parse("<div id=d></div>");
        var d = document.GetElementById("d")!;
        var seen = new List<bool>();
        d.AddEventListener("go", e =>
        {
            e.ReturnValue = true;
            seen.Add(e.ReturnValue);
            e.ReturnValue = false;
            seen.Add(e.ReturnValue);
        });

        var go = new Event("go", new EventInit { Cancelable = true });
        var notCanceled = d.DispatchEvent(go);

        Assert.False(notCanceled);
        Assert.Equal([true, false], seen);
        Assert.True(go.DefaultPrevented);
    }

    [Fact]
    public void ACheckboxWhoseClickIsCanceled_IsRestoredToWhatItWas()
    {
        var document = Parse("<input id=on type=checkbox checked><input id=off type=checkbox>");
        var (on, off) = (document.GetElementById("on")!, document.GetElementById("off")!);
        var states = new List<bool>();
        foreach (var box in new[] { on, off })
        {
            box.AddEventListener("click", e =>
            {
                states.Add(box.Checked);
                e.PreventDefault();
            });
        }

        Click(on);
        Click(off);

        Assert.Equal([false, true], states);
        Assert.True(on.Checked);
        Assert.False(off.Checked);
    }

    [Fact]
    public void ADisabledControl_IsNotClicked_AndAnUncanceledCheckboxToggles()
    {
        var document = Parse("<input id=d type=checkbox disabled><input id=c type=checkbox><input id=h type=hidden><a id=a href=#x>link</a><a id=n>no link</a>");
        var clicks = new List<string>();
        foreach (var id in new[] { "d", "c", "h", "a", "n" })
        {
            var element = document.GetElementById(id)!;
            element.AddEventListener("click", _ => clicks.Add(element.Id));
        }

        Click(document.GetElementById("d")!);
        Click(document.GetElementById("c")!);
        Click(document.GetElementById("h")!);
        Click(document.GetElementById("n")!);

        Assert.Equal(["d", "c", "h", "n"], clicks);
        Assert.True(document.GetElementById("c")!.Checked);
        Assert.False(document.GetElementById("d")!.Checked);
    }

    [Fact]
    public void AListenerThatThrows_IsReportedToTheDocumentAndTheOthersStillRun()
    {
        var document = Parse("<div id=d><b id=b></b></div>");
        var d = document.GetElementById("d")!;
        var b = document.GetElementById("b")!;
        var reported = new List<string>();
        document.EventListenerFailed += (target, error) => reported.Add(((Element)target).Id + ":" + error.Message);
        var after = 0;
        b.AddEventListener("go", _ => throw new InvalidOperationException("one"));
        b.AddEventListener("go", _ => after++);
        d.AddEventListener("go", _ => throw new InvalidOperationException("two"));

        b.DispatchEvent(new Event("go", new EventInit { Bubbles = true }));

        Assert.Equal(["b:one", "d:two"], reported);
        Assert.Equal(1, after);
    }

    [Fact]
    public void AListenerThatThrowsInAFragmentOrWithNoSubscriber_IsOnlyTraced()
    {
        var document = Parse("<div id=d></div>");
        var d = document.GetElementById("d")!;
        var after = 0;
        d.AddEventListener("go", _ => throw new InvalidOperationException("traced"));
        d.AddEventListener("go", _ => after++);
        var fragment = document.CreateDocumentFragment();
        fragment.AddEventListener("go", _ => throw new InvalidOperationException("traced too"));

        d.DispatchEvent(new Event("go"));
        fragment.DispatchEvent(new Event("go"));

        Assert.Equal(1, after);
    }

    [Fact]
    public void RemovingAListenerThatWasNeverAdded_DoesNothing_AndTheTypesWithListenersAreKnown()
    {
        var document = Parse("<div id=d></div>");
        var d = document.GetElementById("d")!;
        var listener = EventListener.From(_ => { });

        d.RemoveEventListener("go", (EventListener?)null);
        d.RemoveEventListener("go", listener);
        Assert.False(d.HasEventListeners("go"));
        d.AddEventListener("go", listener);
        Assert.True(d.HasEventListeners("go"));
        d.RemoveEventListener("other", listener);
        d.RemoveEventListener("go", listener, capture: true);
        Assert.True(d.HasEventListeners("go"));
        Assert.Throws<ArgumentNullException>(() => d.RemoveEventListener(null!, listener));
    }

    [Fact]
    public void AnEventInitializedWhileItIsDispatching_IsLeftAsItWas()
    {
        var document = Parse("<div id=d></div>");
        var d = document.GetElementById("d")!;
        var types = new List<string>();
        d.AddEventListener("go", e =>
        {
            e.InitEvent("changed", true, true);
            types.Add(e.Type);
        });

        d.DispatchEvent(new Event("go"));

        Assert.Equal(["go"], types);
    }
}
