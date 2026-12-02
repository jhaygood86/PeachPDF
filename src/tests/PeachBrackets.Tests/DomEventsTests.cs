using PeachBrackets.Dom;

namespace PeachBrackets.Tests;

/// <summary>The public DOM's events (EventTarget, Event, dispatch along the path, shadow trees and slots), as a consumer uses them.</summary>
public class DomEventsTests
{
    private static Document Parse(string body) => Document.ParseHtmlUnsafe("<!DOCTYPE html><html><body>" + body + "</body></html>");

    private sealed class Signal : IAbortSignalSource
    {
        private event Action? Aborting;

        public bool Aborted { get; private set; }

        public IDisposable Subscribe(Action onAbort)
        {
            Aborting += onAbort;
            return new Unsubscribe(this, onAbort);
        }

        public void Abort()
        {
            Aborted = true;
            Aborting?.Invoke();
        }

        private sealed class Unsubscribe(Signal signal, Action action) : IDisposable
        {
            public void Dispose() => signal.Aborting -= action;
        }
    }

    [Fact]
    public void AnEvent_GoesDownTheCapturePhaseToTheTargetAndBackUpTheBubblePhase()
    {
        var document = Parse("<div id=a><p id=b><span id=c></span></p></div>");
        var log = new List<string>();
        foreach (var id in new[] { "a", "b", "c" })
        {
            var element = document.GetElementById(id)!;
            element.AddEventListener("x", e => log.Add($"{id}-capture-{e.Phase}"), capture: true);
            element.AddEventListener("x", e => log.Add($"{id}-bubble-{e.Phase}"));
        }

        var notCanceled = document.GetElementById("c")!.DispatchEvent(new Event("x", new EventInit { Bubbles = true }));

        Assert.True(notCanceled);
        Assert.Equal(["a-capture-Capturing", "b-capture-Capturing", "c-capture-AtTarget", "c-bubble-AtTarget", "b-bubble-Bubbling", "a-bubble-Bubbling"], log);
    }

    [Fact]
    public void AnEventThatDoesNotBubble_IsNotSeenOnTheWayBack_ButIsOnTheWayDown()
    {
        var document = Parse("<div id=a><span id=c></span></div>");
        var log = new List<string>();
        var a = document.GetElementById("a")!;
        a.AddEventListener("x", _ => log.Add("capture"), capture: true);
        a.AddEventListener("x", _ => log.Add("bubble"));

        document.GetElementById("c")!.DispatchEvent(new Event("x"));

        Assert.Equal(["capture"], log);
    }

    [Fact]
    public void TheEventKnowsItsTargetAndCurrentTarget_AndNoneAfterTheDispatch()
    {
        var document = Parse("<div id=a><span id=c></span></div>");
        var a = document.GetElementById("a")!;
        var c = document.GetElementById("c")!;
        EventTarget? target = null, current = null;
        a.AddEventListener("x", e => (target, current) = (e.Target, e.CurrentTarget));
        var e = new Event("x", new EventInit { Bubbles = true });

        c.DispatchEvent(e);

        Assert.Same(c, target);
        Assert.Same(a, current);
        Assert.Null(e.CurrentTarget);
        Assert.Equal(EventPhase.None, e.Phase);
        Assert.Empty(e.ComposedPath());
    }

    [Fact]
    public void StopPropagation_KeepsTheEventFromTheNextTargets_StopImmediatePropagationFromTheRestOfTheTarget()
    {
        var document = Parse("<div id=a><span id=c></span></div>");
        var log = new List<string>();
        var c = document.GetElementById("c")!;
        c.AddEventListener("x", e => { log.Add("c1"); e.StopPropagation(); });
        c.AddEventListener("x", _ => log.Add("c2"));
        document.GetElementById("a")!.AddEventListener("x", _ => log.Add("a"));
        c.DispatchEvent(new Event("x", new EventInit { Bubbles = true }));
        Assert.Equal(["c1", "c2"], log);

        log.Clear();
        var d = document.CreateElement("d");
        d.AddEventListener("x", e => { log.Add("d1"); e.StopImmediatePropagation(); });
        d.AddEventListener("x", _ => log.Add("d2"));
        d.DispatchEvent(new Event("x"));
        Assert.Equal(["d1"], log);
    }

    [Fact]
    public void AnEventThatWasStopped_CanBeDispatchedAgainAndReachesEverything()
    {
        var document = Parse("<div id=a><span id=c></span></div>");
        var log = new List<string>();
        var c = document.GetElementById("c")!;
        var first = true;
        c.AddEventListener("x", e => { if (first) e.StopPropagation(); });
        document.GetElementById("a")!.AddEventListener("x", _ => log.Add("a"));
        var e = new Event("x", new EventInit { Bubbles = true });

        c.DispatchEvent(e);
        first = false;
        c.DispatchEvent(e);

        Assert.Equal(["a"], log);
    }

    [Fact]
    public void ADuplicateListenerIsAddedOnce_OneWithAnotherCaptureFlagIsAnother_AndOnceRunsOnce()
    {
        var document = Parse("<p id=p></p>");
        var p = document.GetElementById("p")!;
        var count = 0;
        var listener = EventListener.From(_ => count++);
        p.AddEventListener("x", listener);
        p.AddEventListener("x", listener);
        p.AddEventListener("x", listener, new AddEventListenerOptions { Capture = true });
        p.AddEventListener("x", EventListener.From(_ => count += 100), new AddEventListenerOptions { Once = true });

        p.DispatchEvent(new Event("x"));
        p.DispatchEvent(new Event("x"));

        Assert.Equal(2 * 2 + 100, count);

        p.RemoveEventListener("x", listener);
        p.RemoveEventListener("x", listener, capture: true);
        count = 0;
        p.DispatchEvent(new Event("x"));
        Assert.Equal(0, count);
    }

    [Fact]
    public void ADelegateListenerIsTheSameListenerWhenItIsTheSameDelegate()
    {
        var document = Parse("<p id=p></p>");
        var p = document.GetElementById("p")!;
        var count = 0;
        Action<Event> handler = _ => count++;

        p.AddEventListener("x", handler);
        p.AddEventListener("x", handler);
        p.DispatchEvent(new Event("x"));
        Assert.Equal(1, count);

        p.RemoveEventListener("x", handler);
        p.DispatchEvent(new Event("x"));
        Assert.Equal(1, count);
        Assert.False(p.HasEventListeners("x"));
    }

    [Fact]
    public void AListenerRemovedOrAddedWhileTheEventIsDispatched_DoesNotChangeWhatThisDispatchRuns()
    {
        var document = Parse("<p id=p></p>");
        var p = document.GetElementById("p")!;
        var log = new List<string>();
        var second = EventListener.From(_ => log.Add("second"));
        p.AddEventListener("x", EventListener.From(_ =>
        {
            log.Add("first");
            p.RemoveEventListener("x", second);
            p.AddEventListener("x", _ => log.Add("added"));
        }));
        p.AddEventListener("x", second);

        p.DispatchEvent(new Event("x"));

        Assert.Equal(["first"], log);
        log.Clear();
        p.DispatchEvent(new Event("x"));
        Assert.Equal(["first", "added"], log);
    }

    [Fact]
    public void ASignalThatAbortsTakesTheListenerOut_AndAnAbortedOneAddsNothing()
    {
        var document = Parse("<p id=p></p>");
        var p = document.GetElementById("p")!;
        var count = 0;
        var signal = new Signal();
        p.AddEventListener("x", EventListener.From(_ => count++), new AddEventListenerOptions { Signal = signal });

        p.DispatchEvent(new Event("x"));
        signal.Abort();
        p.DispatchEvent(new Event("x"));
        p.AddEventListener("x", EventListener.From(_ => count += 10), new AddEventListenerOptions { Signal = signal });
        p.DispatchEvent(new Event("x"));

        Assert.Equal(1, count);
    }

    [Fact]
    public void PreventDefault_CancelsOnlyACancelableEventOutsideAPassiveListener()
    {
        var document = Parse("<p id=p></p>");
        var p = document.GetElementById("p")!;

        p.AddEventListener("c", e => e.PreventDefault());
        Assert.False(p.DispatchEvent(new Event("c", new EventInit { Cancelable = true })));
        Assert.True(p.DispatchEvent(new Event("c")));

        p.AddEventListener("passive", EventListener.From(e => e.PreventDefault()), new AddEventListenerOptions { Passive = true });
        var passive = new Event("passive", new EventInit { Cancelable = true });
        Assert.True(p.DispatchEvent(passive));
        Assert.False(passive.DefaultPrevented);
    }

    [Fact]
    public void ADispatchedEventCannotBeDispatchedWhileItIsDispatched_AndAListenerThatThrowsDoesNotStopTheRest()
    {
        var document = Parse("<p id=p></p>");
        var p = document.GetElementById("p")!;
        var failures = new List<Exception>();
        document.EventListenerFailed += (_, exception) => failures.Add(exception);
        var log = new List<string>();
        DomException? refused = null;
        p.AddEventListener("x", e =>
        {
            refused = Assert.Throws<DomException>(() => p.DispatchEvent(e));
            throw new InvalidOperationException("boom");
        });
        p.AddEventListener("x", _ => log.Add("after"));

        Assert.True(p.DispatchEvent(new Event("x")));

        Assert.Equal(DomException.InvalidStateError, refused!.Name);
        Assert.Equal(["after"], log);
        Assert.Equal("boom", Assert.Single(failures).Message);
    }

    [Fact]
    public void EventsReachTheDocument_WhenTheTargetIsInIt_AndNotWhenItIsNot()
    {
        var document = Parse("<div id=a><span id=c></span></div>");
        var count = 0;
        document.AddEventListener("x", _ => count++);
        document.GetElementById("c")!.DispatchEvent(new Event("x", new EventInit { Bubbles = true }));
        Assert.Equal(1, count);

        document.GetElementById("c")!.DispatchEvent(new Event("x"));
        Assert.Equal(1, count);

        document.CreateElement("loose").DispatchEvent(new Event("x", new EventInit { Bubbles = true }));
        Assert.Equal(1, count);
    }

    [Fact]
    public void ATargetThatIsNotANode_IsAnEventTargetOnItsOwn()
    {
        var target = new EventTarget();
        var types = new List<string>();
        target.AddEventListener("a", e => types.Add(e.Type + ":" + (ReferenceEquals(e.Target, target))));

        target.DispatchEvent(new Event("a"));
        target.DispatchEvent(new CustomEvent("a", detail: 42));

        Assert.Equal(["a:True", "a:True"], types);
    }

    [Fact]
    public void AnEventThatIsComposed_LeavesAShadowTreeAsItsHost_AndOneThatIsNotStaysIn()
    {
        var document = Parse("<div id=host></div>");
        var host = document.GetElementById("host")!;
        var shadow = host.AttachShadow(new ShadowRootInit(ShadowRootMode.Open));
        shadow.InnerHtml = "<p id=inner></p>";
        var inner = shadow.GetElementById("inner")!;
        var seenOnHost = new List<(EventTarget? Target, EventTarget? Current)>();
        host.AddEventListener("x", e => seenOnHost.Add((e.Target, e.CurrentTarget)));
        var seenOnShadow = 0;
        shadow.AddEventListener("x", _ => seenOnShadow++);

        inner.DispatchEvent(new Event("x", new EventInit { Bubbles = true }));
        Assert.Empty(seenOnHost);
        Assert.Equal(1, seenOnShadow);

        inner.DispatchEvent(new Event("x", new EventInit { Bubbles = true, Composed = true }));
        Assert.Equal((host, host), Assert.Single(seenOnHost));
        Assert.Equal(2, seenOnShadow);
    }

    [Fact]
    public void ComposedPath_LeavesOutWhatAClosedShadowTreeHoldsFromOutsideIt_AndHasItFromInside()
    {
        var document = Parse("<div id=host></div>");
        var host = document.GetElementById("host")!;
        var shadow = host.AttachShadow(new ShadowRootInit(ShadowRootMode.Closed));
        shadow.InnerHtml = "<p id=inner></p>";
        var inner = shadow.GetElementById("inner")!;
        IReadOnlyList<EventTarget> fromHost = [], fromInner = [];
        host.AddEventListener("x", e => fromHost = e.ComposedPath());
        inner.AddEventListener("x", e => fromInner = e.ComposedPath());

        inner.DispatchEvent(new Event("x", new EventInit { Bubbles = true, Composed = true }));

        Assert.Equal(new EventTarget[] { host, document.Body!, document.DocumentElement!, document }, fromHost.Take(4));
        Assert.Equal(new EventTarget[] { inner, shadow, host }, fromInner.Take(3));
    }

    [Fact]
    public void AnEventGoesThroughTheSlotAChildOfAHostIsAssignedTo()
    {
        var document = Parse("<div id=host><b id=child></b></div>");
        var host = document.GetElementById("host")!;
        var shadow = host.AttachShadow(new ShadowRootInit(ShadowRootMode.Open));
        shadow.InnerHtml = "<section id=wrapper><slot id=s></slot></section>";
        var log = new List<string>();
        foreach (var id in new[] { "s", "wrapper" })
        {
            shadow.GetElementById(id)!.AddEventListener("x", _ => log.Add(id));
        }

        shadow.AddEventListener("x", _ => log.Add("shadow"));
        host.AddEventListener("x", _ => log.Add("host"));

        document.GetElementById("child")!.DispatchEvent(new Event("x", new EventInit { Bubbles = true }));

        Assert.Equal(["s", "wrapper", "shadow", "host"], log);
    }

    [Fact]
    public void ARelatedTarget_IsSeenAsTheHostFromOutsideItsShadowTree()
    {
        var document = Parse("<div id=host></div><p id=out></p>");
        var host = document.GetElementById("host")!;
        var shadow = host.AttachShadow(new ShadowRootInit(ShadowRootMode.Open));
        shadow.InnerHtml = "<i id=inner></i>";
        var inner = shadow.GetElementById("inner")!;
        var outside = document.GetElementById("out")!;
        EventTarget? relatedAtOutside = null, relatedAtInner = null;
        outside.AddEventListener("mouseover", e => relatedAtOutside = ((MouseEvent)e).RelatedTarget);
        inner.AddEventListener("mouseover", e => relatedAtInner = ((MouseEvent)e).RelatedTarget);

        // The pointer came from the inside of the shadow tree to the outside element: the outside sees the host, the inside sees what it is.
        outside.DispatchEvent(new MouseEvent("mouseover", new EventInit { Bubbles = true, Composed = true }, relatedTarget: inner));
        inner.DispatchEvent(new MouseEvent("mouseover", new EventInit { Bubbles = true, Composed = true }, relatedTarget: outside));

        Assert.Same(host, relatedAtOutside);
        Assert.Same(outside, relatedAtInner);
    }

    [Fact]
    public void AnEventWhoseTargetAndRelatedTargetAreTheSame_IsNotDispatched()
    {
        var document = Parse("<div id=host></div>");
        var host = document.GetElementById("host")!;
        var shadow = host.AttachShadow(new ShadowRootInit(ShadowRootMode.Open));
        shadow.InnerHtml = "<i id=inner></i>";
        var count = 0;
        var inner = shadow.GetElementById("inner")!;
        inner.AddEventListener("mouseover", _ => count++);

        // The target and the related target are one to the outside: the standard sends nothing.
        host.AddEventListener("mouseover", _ => count++);
        inner.DispatchEvent(new MouseEvent("mouseover", new EventInit { Bubbles = true, Composed = true }, relatedTarget: host));

        Assert.Equal(1, count);
    }

    [Fact]
    public void AnEventIsTrustedOnlyWhenTheEngineMadeIt_AndHasATimeStamp()
    {
        var e = new Event("x");

        Assert.False(e.IsTrusted);
        Assert.True(e.TimeStamp > 0);
        Assert.Equal("x", e.Type);
        Assert.False(e.Bubbles);
        Assert.False(e.Cancelable);
        Assert.False(e.Composed);
    }
}
