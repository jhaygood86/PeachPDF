using System;

namespace PeachBrackets.Dom;

// A node is an event target: its path is its ancestors, through the slot it is assigned to and out of a shadow tree to its host, and ends at the window of its document.
public abstract partial class Node : EventTarget
{
    internal override EventTarget? GetTheParent(Event e) => SlotAlgorithms.AssignedSlotAnyMode(this) ?? (EventTarget?)ParentNode;

    internal override bool IsDefaultPassiveTarget =>
        this is Document || this is Element element && element.OwnerDocument is { } document && (ReferenceEquals(document.DocumentElement, element) || ReferenceEquals(document.Body, element));

    internal override void ReportListenerException(Exception exception, Event e)
    {
        if ((this as Document ?? OwnerDocument) is { } document && document.RaiseListenerFailed(this, exception))
        {
            return;
        }

        base.ReportListenerException(exception, e);
    }
}

public sealed partial class ShadowRoot
{
    // A shadow root passes the event on to its host, unless the event is not composed and started inside this tree.
    internal override EventTarget? GetTheParent(Event e) =>
        !e.Composed && e.Path.Count > 0 && e.Path[0].InvocationTarget is Node first && ReferenceEquals(first.GetRootNode(), this) ? null : Host;
}

public sealed partial class Document
{
    /// <summary>The window of the document, when it is shown in a browsing context (a page, an iframe); null for a document nothing shows, whose events stop at it.</summary>
    public Window? DefaultView { get; private set; }

    /// <summary>Gives the document a window (it is shown in a browsing context), and returns it.</summary>
    internal Window AttachWindow() => DefaultView ??= new Window(this);

    /// <summary>Told when a listener of an event of this document's tree threw; without a subscriber the exception is traced and the dispatch goes on.</summary>
    public event Action<EventTarget, Exception>? EventListenerFailed;

    internal bool RaiseListenerFailed(EventTarget target, Exception exception)
    {
        if (EventListenerFailed is not { } handlers)
        {
            return false;
        }

        handlers(target, exception);
        return true;
    }

    // A document passes the event on to its window, which a load event does not reach.
    internal override EventTarget? GetTheParent(Event e) => e.Type == "load" ? null : DefaultView;
}
