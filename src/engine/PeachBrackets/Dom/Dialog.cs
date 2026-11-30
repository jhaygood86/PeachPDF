using System;
using System.Linq;

namespace PeachBrackets.Dom;

public partial class Element
{
    private bool _modalDialog;
    private Element? _previouslyFocused;
    private string _returnValue = string.Empty;

    private void RequireDialog()
    {
        if (!IsHtmlElement || LocalName != "dialog")
        {
            throw new DomException(DomException.NotSupportedError, "The element is not a dialog.");
        }
    }

    /// <summary>For a <c>dialog</c> element, whether it was opened with <see cref="ShowModal"/> and is still open (what <c>:modal</c> matches).</summary>
    public bool IsModalDialog => _modalDialog && HasAttribute("open");

    /// <summary>For a <c>dialog</c> element, the value it was closed with (the standard's <c>returnValue</c>); empty until it is closed with one.</summary>
    public string ReturnValue
    {
        get => _returnValue;
        set => _returnValue = value ?? string.Empty;
    }

    /// <summary>Opens a <c>dialog</c> element without making it modal (the standard's <c>show</c>) and moves the focus into it.</summary>
    /// <exception cref="DomException">the element is not a dialog (<see cref="DomException.NotSupportedError"/>), or is open as a modal (<see cref="DomException.InvalidStateError"/>)</exception>
    public void Show()
    {
        RequireDialog();
        if (HasAttribute("open"))
        {
            if (_modalDialog)
            {
                throw new DomException(DomException.InvalidStateError, "The dialog is already open as a modal dialog.");
            }

            return;
        }

        _previouslyFocused = OwnerDocument?.FocusedElement;
        SetAttribute("open", string.Empty);
        _modalDialog = false;
        RunDialogFocusingSteps();
    }

    /// <summary>Opens a <c>dialog</c> element as a modal (the standard's <c>showModal</c>) and moves the focus into it. The page behind it is not made inert here.</summary>
    /// <exception cref="DomException">the element is not a dialog (<see cref="DomException.NotSupportedError"/>), is open but not as a modal, is not in a document, or is a popover that is showing (<see cref="DomException.InvalidStateError"/>)</exception>
    public void ShowModal()
    {
        RequireDialog();
        if (HasAttribute("open"))
        {
            if (_modalDialog)
            {
                return;
            }

            throw new DomException(DomException.InvalidStateError, "The dialog is already open and is not modal.");
        }

        if (!IsConnected)
        {
            throw new DomException(DomException.InvalidStateError, "The dialog is not in a document.");
        }

        if (PopoverOpen)
        {
            throw new DomException(DomException.InvalidStateError, "The dialog is a popover that is showing.");
        }

        _previouslyFocused = OwnerDocument?.FocusedElement;
        SetAttribute("open", string.Empty);
        _modalDialog = true;
        OwnerDocument?.NoteChanged();
        RunDialogFocusingSteps();
    }

    /// <summary>Closes a <c>dialog</c> element that is open (the standard's <c>close</c>): its <see cref="ReturnValue"/> is set when a value is given, a modal one gives the focus back to what had it, and a <c>close</c> event follows.</summary>
    /// <param name="returnValue">the value to keep, or null to keep what <see cref="ReturnValue"/> holds</param>
    /// <exception cref="DomException">the element is not a dialog (<see cref="DomException.NotSupportedError"/>)</exception>
    public void Close(string? returnValue = null)
    {
        RequireDialog();
        if (!HasAttribute("open"))
        {
            return;
        }

        if (returnValue is not null)
        {
            _returnValue = returnValue;
        }

        var wasModal = _modalDialog;
        RemoveAttribute("open");
        _modalDialog = false;
        if (wasModal)
        {
            OwnerDocument?.NoteChanged();
        }

        var previous = _previouslyFocused;
        _previouslyFocused = null;
        if (wasModal && previous is { IsConnected: true })
        {
            previous.Focus();
        }

        // The standard queues a task for the event.
        OwnerDocument?.Microtasks.Enqueue(() => DispatchTrustedEvent(new Event("close")));
    }

    /// <summary>Asks a <c>dialog</c> element to close, as the user does with the Escape key (the standard's <c>requestClose</c>): a <c>cancel</c> event is sent, and the dialog closes unless a listener canceled it.</summary>
    /// <param name="returnValue">the value to close it with, or null</param>
    /// <exception cref="DomException">the element is not a dialog (<see cref="DomException.NotSupportedError"/>)</exception>
    public void RequestClose(string? returnValue = null)
    {
        RequireDialog();
        if (!HasAttribute("open"))
        {
            return;
        }

        if (DispatchTrustedEvent(new Event("cancel", new EventInit { Cancelable = true })))
        {
            Close(returnValue);
        }
    }

    // The standard's "dialog focusing steps": the first element inside with autofocus that can take the focus, else the first one that can, else (for a modal) nothing moves.
    private void RunDialogFocusingSteps()
    {
        var candidates = QuerySelectorAll("*").Where(element => element.IsFocusable()).ToList();
        var target = candidates.FirstOrDefault(element => element.HasAttribute("autofocus")) ?? candidates.FirstOrDefault();
        target?.Focus();
    }
}
