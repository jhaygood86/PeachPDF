using PeachBrackets.Dom;

namespace PeachBrackets.Tests;

/// <summary>The public DOM's MutationObserver: what it is told, to whom, when, and what a removed node keeps being watched for.</summary>
public class DomMutationObserverTests
{
    private static Document Parse(string body) => Document.ParseHtmlUnsafe("<!DOCTYPE html><html><head></head><body>" + body + "</body></html>");

    private static (MutationObserver Observer, List<MutationRecord> Seen) Watch(Document document, Node target, MutationObserverInit init)
    {
        var seen = new List<MutationRecord>();
        var observer = new MutationObserver((records, _) => seen.AddRange(records));
        observer.Observe(target, init);
        return (observer, seen);
    }

    [Fact]
    public void ChangesAreTold_OnlyWhenDelivered_AndInOrder()
    {
        var document = Parse("<div id=d></div>");
        var d = document.GetElementById("d")!;
        var (_, seen) = Watch(document, d, new MutationObserverInit { ChildList = true, Attributes = true });

        d.SetAttribute("a", "1");
        d.AppendChild(document.CreateElement("p"));
        Assert.Empty(seen);

        document.DeliverMutationRecords();
        Assert.Equal([MutationKind.Attributes, MutationKind.ChildList], seen.Select(r => r.Kind));
        Assert.Equal("a", seen[0].AttributeName);
        Assert.Single(seen[1].AddedNodes);
    }

    [Fact]
    public void AScheduler_DeliversAfterTheCodeThatMadeTheChange_OnceForManyChanges()
    {
        var document = Parse("<div id=d></div>");
        var queued = new List<Action>();
        document.Microtasks.Scheduler = queued.Add;
        var d = document.GetElementById("d")!;
        var calls = 0;
        var observer = new MutationObserver((records, _) => calls += records.Count);
        observer.Observe(d, new MutationObserverInit { Attributes = true });

        d.SetAttribute("a", "1");
        d.SetAttribute("b", "2");
        Assert.Single(queued);
        Assert.Equal(0, calls);

        queued[0]();
        Assert.Equal(2, calls);
        Assert.True(document.Microtasks.IsEmpty);
    }

    [Fact]
    public void TheOptions_PickWhatIsSeen_AndTheOldValue()
    {
        var document = Parse("<div id=d a=1 b=2>text</div>");
        var d = document.GetElementById("d")!;
        var text = (PeachBrackets.Dom.Text)d.FirstChild!;
        var (_, seen) = Watch(document, d, new MutationObserverInit { Subtree = true, AttributeFilter = ["a"], AttributeOldValue = true, CharacterData = true });

        d.SetAttribute("b", "20");
        d.SetAttribute("a", "10");
        text.Data = "changed";
        document.DeliverMutationRecords();

        Assert.Equal(2, seen.Count);
        Assert.Equal(("a", "1"), (seen[0].AttributeName, seen[0].OldValue));
        Assert.Equal(MutationKind.CharacterData, seen[1].Kind);
        Assert.Null(seen[1].OldValue);
    }

    [Fact]
    public void ADescendantIsSeenOnlyWithSubtree()
    {
        var document = Parse("<div id=d><p id=p></p></div>");
        var d = document.GetElementById("d")!;
        var p = document.GetElementById("p")!;
        var (_, plain) = Watch(document, d, new MutationObserverInit { Attributes = true });
        var (_, deep) = Watch(document, d, new MutationObserverInit { Attributes = true, Subtree = true });

        p.SetAttribute("x", "1");
        document.DeliverMutationRecords();

        Assert.Empty(plain);
        Assert.Single(deep);
    }

    [Fact]
    public void ARemovedNodeStaysWatchedUntilDelivery()
    {
        var document = Parse("<div id=d><p id=p></p></div>");
        var d = document.GetElementById("d")!;
        var p = document.GetElementById("p")!;
        var (_, seen) = Watch(document, d, new MutationObserverInit { ChildList = true, Attributes = true, Subtree = true });

        d.RemoveChild(p);
        p.SetAttribute("late", "1");
        document.DeliverMutationRecords();
        Assert.Equal([MutationKind.ChildList, MutationKind.Attributes], seen.Select(r => r.Kind));

        // Once delivered, the removed node is no longer watched.
        seen.Clear();
        p.SetAttribute("later", "1");
        document.DeliverMutationRecords();
        Assert.Empty(seen);
    }

    [Fact]
    public void TakeRecordsAndDisconnect_EmptyTheQueue()
    {
        var document = Parse("<div id=d></div>");
        var d = document.GetElementById("d")!;
        var (observer, seen) = Watch(document, d, new MutationObserverInit { Attributes = true });

        d.SetAttribute("a", "1");
        Assert.Single(observer.TakeRecords());
        document.DeliverMutationRecords();
        Assert.Empty(seen);

        d.SetAttribute("b", "1");
        observer.Disconnect();
        d.SetAttribute("c", "1");
        document.DeliverMutationRecords();
        Assert.Empty(seen);
    }

    [Fact]
    public void AnObserveCallThatAsksForNothing_IsRefused_AndObservingAgainReplacesTheOptions()
    {
        var document = Parse("<div id=d></div>");
        var d = document.GetElementById("d")!;
        var observer = new MutationObserver((_, _) => { });

        Assert.Throws<ArgumentException>(() => observer.Observe(d, new MutationObserverInit()));
        Assert.Throws<ArgumentException>(() => observer.Observe(d, new MutationObserverInit { Attributes = false, AttributeOldValue = true }));

        observer.Observe(d, new MutationObserverInit { Attributes = true });
        observer.Observe(d, new MutationObserverInit { ChildList = true });
        d.SetAttribute("a", "1");
        Assert.Empty(observer.TakeRecords());
        d.AppendChild(document.CreateElement("i"));
        Assert.Single(observer.TakeRecords());
    }
}

/// <summary>The microtask queue: first in first out, nested checkpoints do nothing, and what a microtask queues runs in the same checkpoint.</summary>
public class DomMicrotaskQueueTests
{
    [Fact]
    public void ACheckpoint_RunsWhatWasQueuedInOrder_IncludingWhatTheMicrotasksQueue()
    {
        var queue = new MicrotaskQueue();
        var order = new List<string>();
        queue.Enqueue(() =>
        {
            order.Add("a");
            queue.Enqueue(() => order.Add("c"));
            queue.PerformCheckpoint();
            order.Add("a-end");
        });
        queue.Enqueue(() => order.Add("b"));

        queue.PerformCheckpoint();

        Assert.Equal(["a", "a-end", "b", "c"], order);
        Assert.True(queue.IsEmpty);
    }

    [Fact]
    public void TheSchedulerIsToldOnceWhenTheQueueGoesNonEmpty_AndAFailureIsThrownAfterTheRest()
    {
        var queue = new MicrotaskQueue();
        var told = 0;
        queue.Scheduler = _ => told++;
        var ran = false;

        queue.Enqueue(() => throw new InvalidOperationException("boom"));
        queue.Enqueue(() => ran = true);

        Assert.Equal(1, told);
        Assert.Throws<InvalidOperationException>(queue.PerformCheckpoint);
        Assert.True(ran);
    }
}
