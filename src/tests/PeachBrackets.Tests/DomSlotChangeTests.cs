using PeachBrackets.Dom;

namespace PeachBrackets.Tests;

/// <summary>slotchange as the public DOM fires it: when the nodes assigned to a slot change, once for the change, after the code that made it.</summary>
public class DomSlotChangeTests
{
    private static (Document Document, Element Host, Element Slot, List<string> Log) Page()
    {
        var document = Document.ParseHtmlUnsafe("<!DOCTYPE html><html><head></head><body><div id=h><b id=a slot=s></b></div></body></html>");
        var host = document.GetElementById("h")!;
        var root = host.AttachShadow(new ShadowRootInit(ShadowRootMode.Open));
        root.InnerHtml = "<slot name=s></slot><slot></slot>";
        var log = new List<string>();
        foreach (var slot in root.QuerySelectorAll("slot"))
        {
            var name = slot.GetAttribute("name") ?? "default";
            slot.AddEventListener("slotchange", e => log.Add(name + ":" + e.Bubbles + ":" + e.Composed));
        }

        document.TrackSlotChanges();

        // Building the tree was a change too: it is told before the page is used.
        document.Microtasks.PerformCheckpoint();
        log.Clear();
        return (document, host, root.QuerySelector("slot[name=s]")!, log);
    }

    [Fact]
    public void ANodeAddedToASlot_FiresSlotChangeAfterTheCheckpoint_AndNotBefore()
    {
        var (document, host, _, log) = Page();

        var added = document.CreateElement("i");
        added.SetAttribute("slot", "s");
        host.AppendChild(added);
        Assert.Empty(log);

        document.Microtasks.PerformCheckpoint();
        Assert.Equal(["s:True:False"], log);
    }

    [Fact]
    public void SeveralChangesInOneGo_FireOnce_AndAChangeThatMovesANodeFiresForBothSlots()
    {
        var (document, host, _, log) = Page();

        host.AppendChild(document.CreateElement("u"));
        host.AppendChild(document.CreateElement("u"));
        host.FirstElementChild!.SetAttribute("slot", "other");
        document.GetElementById("a")!.RemoveAttribute("slot");
        document.Microtasks.PerformCheckpoint();

        Assert.Equal(["s:True:False", "default:True:False"], log);
    }

    [Fact]
    public void AChangeThatLeavesTheSlotsAsTheyWere_FiresNothing()
    {
        var (document, host, _, log) = Page();

        host.SetAttribute("class", "x");
        document.GetElementById("a")!.SetAttribute("data-x", "1");
        document.Microtasks.PerformCheckpoint();

        Assert.Empty(log);
    }

    [Fact]
    public void ARenamedSlot_ReceivesTheNodesOfItsNewName()
    {
        var (document, _, slot, log) = Page();

        slot.SetAttribute("name", "gone");
        document.Microtasks.PerformCheckpoint();

        Assert.Contains("s:True:False", log);
    }
}
