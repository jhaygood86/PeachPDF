using PeachBrackets.Dom;

namespace PeachBrackets.Tests;

/// <summary>Options that imply others, options that contradict each other, observing again, and a callback that throws.</summary>
public class DomMutationObserverOptionsTests
{
    private static Document Parse(string body) => Document.ParseHtmlUnsafe("<!DOCTYPE html><html><head></head><body>" + body + "</body></html>");

    [Fact]
    public void AnOldValueOrAFilter_ImpliesAttributes_AndAnOldTextImpliesCharacterData()
    {
        var document = Parse("<div id=d a=1 b=2>text</div>");
        var d = document.GetElementById("d")!;
        var withOld = new List<MutationRecord>();
        var filtered = new List<MutationRecord>();
        var text = new List<MutationRecord>();
        new MutationObserver((records, _) => withOld.AddRange(records)).Observe(d, new MutationObserverInit { AttributeOldValue = true });
        new MutationObserver((records, _) => filtered.AddRange(records)).Observe(d, new MutationObserverInit { AttributeFilter = ["a"] });
        new MutationObserver((records, _) => text.AddRange(records)).Observe(d.FirstChild!, new MutationObserverInit { CharacterDataOldValue = true });

        d.SetAttribute("a", "10");
        d.SetAttribute("b", "20");
        ((CharacterData)d.FirstChild!).Data = "changed";
        document.DeliverMutationRecords();

        Assert.Equal(["1", "2"], withOld.Select(record => record.OldValue));
        Assert.Equal(["a"], filtered.Select(record => record.AttributeName));
        Assert.Equal(["text"], text.Select(record => record.OldValue));
    }

    [Fact]
    public void OneObserverWatchingTwoWays_IsToldOnceAndWithTheOldValueWhenEitherWantsIt()
    {
        var document = Parse("<div id=d a=1><span id=s b=1></span></div>");
        var d = document.GetElementById("d")!;
        var s = document.GetElementById("s")!;
        var seen = new List<MutationRecord>();
        var observer = new MutationObserver((records, _) => seen.AddRange(records));
        observer.Observe(d, new MutationObserverInit { Attributes = true, Subtree = true });
        observer.Observe(s, new MutationObserverInit { AttributeOldValue = true });

        s.SetAttribute("b", "2");
        document.DeliverMutationRecords();

        var record = Assert.Single(seen);
        Assert.Equal("1", record.OldValue);
    }

    [Fact]
    public void ObservingAgain_ReplacesTheOptionsAndDropsWhatTheOldOnesLeftOnRemovedNodes()
    {
        var document = Parse("<div id=d><p id=p></p></div>");
        var d = document.GetElementById("d")!;
        var p = document.GetElementById("p")!;
        var seen = new List<MutationRecord>();
        var observer = new MutationObserver((records, _) => seen.AddRange(records));
        observer.Observe(d, new MutationObserverInit { Attributes = true, Subtree = true });

        d.RemoveChild(p);
        observer.Observe(d, new MutationObserverInit { ChildList = true });
        p.SetAttribute("late", "1");
        d.AppendChild(document.CreateElement("i"));
        document.DeliverMutationRecords();

        Assert.DoesNotContain(seen, record => record.Kind == MutationKind.Attributes && ReferenceEquals(record.Target, p) && record.AttributeName == "late");
        Assert.Contains(seen, record => record.Kind == MutationKind.ChildList && record.AddedNodes.Count == 1);
    }

    [Fact]
    public void OptionsThatContradictEachOther_AreRefused()
    {
        var document = Parse("<div id=d></div>");
        var d = document.GetElementById("d")!;
        var observer = new MutationObserver((_, _) => { });

        Assert.Throws<ArgumentException>(() => observer.Observe(d, new MutationObserverInit()));
        Assert.Throws<ArgumentException>(() => observer.Observe(d, new MutationObserverInit { ChildList = true, Attributes = false, AttributeOldValue = true }));
        Assert.Throws<ArgumentException>(() => observer.Observe(d, new MutationObserverInit { ChildList = true, Attributes = false, AttributeFilter = ["a"] }));
        Assert.Throws<ArgumentException>(() => observer.Observe(d, new MutationObserverInit { ChildList = true, CharacterData = false, CharacterDataOldValue = true }));
        Assert.Throws<ArgumentNullException>(() => observer.Observe(null!, new MutationObserverInit { ChildList = true }));
    }

    [Fact]
    public void ACallbackThatThrows_DoesNotStopTheOthersAndItsErrorIsRaisedAfterThem()
    {
        var document = Parse("<div id=d></div>");
        var d = document.GetElementById("d")!;
        var delivered = 0;
        new MutationObserver((_, _) => throw new InvalidOperationException("first")).Observe(d, new MutationObserverInit { Attributes = true });
        new MutationObserver((_, _) => delivered++).Observe(d, new MutationObserverInit { Attributes = true });

        d.SetAttribute("a", "1");
        var error = Assert.Throws<InvalidOperationException>(() => document.DeliverMutationRecords());

        Assert.Equal("first", error.Message);
        Assert.Equal(1, delivered);
    }
}
