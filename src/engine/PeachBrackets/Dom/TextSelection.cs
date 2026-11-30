using System;

namespace PeachBrackets.Dom;

/// <summary>How <see cref="Element.SetRangeText(string, int, int, SelectionMode)"/> leaves the selection (the standard's <c>SelectionMode</c>).</summary>
public enum SelectionMode
{
    /// <summary>Keep the selection on the same text, moved by the replacement.</summary>
    Preserve,

    /// <summary>Select the replacement.</summary>
    Select,

    /// <summary>Put the caret before the replacement.</summary>
    Start,

    /// <summary>Put the caret after the replacement.</summary>
    End,
}

public partial class Element
{
    /// <summary>Whether the control holds text that has a selection: a <c>textarea</c>, or an <c>input</c> of type text, search, tel, url or password.</summary>
    public bool HasTextSelection => Is("textarea") || (Is("input") && InputType is "text" or "search" or "tel" or "url" or "password");

    private void RequireSelectable()
    {
        if (!HasTextSelection)
        {
            throw new DomException(DomException.InvalidStateError, "The element's type does not support selection.");
        }
    }

    private void MoveSelectionToEndIfChanged(string before)
    {
        // Only a control with a text entry cursor position (a type the selection applies to) moves it.
        var after = Value;
        if (after != before && HasTextSelection)
        {
            var state = FormState;
            state.SelectionStart = state.SelectionEnd = after.Length;
            state.SelectionDirection = "none";
        }
    }

    /// <summary>The index of the first selected UTF-16 unit of the text, or null when the control has no text selection (the standard's <c>selectionStart</c>). Setting it moves the end along when it would pass it.</summary>
    /// <exception cref="DomException">set on a control with no text selection (<see cref="DomException.InvalidStateError"/>)</exception>
    public int? SelectionStart
    {
        get => HasTextSelection ? Math.Min(FormState.SelectionStart, Value.Length) : null;
        set
        {
            RequireSelectable();
            var start = Math.Max(value ?? 0, 0);
            ChangeSelection(start, Math.Max(FormState.SelectionEnd, start), FormState.SelectionDirection);
        }
    }

    /// <summary>The index after the last selected UTF-16 unit, or null when the control has no text selection (the standard's <c>selectionEnd</c>).</summary>
    /// <exception cref="DomException">set on a control with no text selection (<see cref="DomException.InvalidStateError"/>)</exception>
    public int? SelectionEnd
    {
        get => HasTextSelection ? Math.Min(FormState.SelectionEnd, Value.Length) : null;
        set
        {
            RequireSelectable();
            ChangeSelection(FormState.SelectionStart, Math.Max(value ?? 0, 0), FormState.SelectionDirection);
        }
    }

    /// <summary>The direction the selection was made in, <c>forward</c>, <c>backward</c> or <c>none</c>, or null when the control has no text selection (the standard's <c>selectionDirection</c>).</summary>
    /// <exception cref="DomException">set on a control with no text selection (<see cref="DomException.InvalidStateError"/>)</exception>
    public string? SelectionDirection
    {
        get => HasTextSelection ? FormState.SelectionDirection : null;
        set
        {
            RequireSelectable();
            ChangeSelection(FormState.SelectionStart, FormState.SelectionEnd, DirectionOf(value));
        }
    }

    private static string DirectionOf(string? direction) => direction is "forward" or "backward" ? direction : "none";

    private void ChangeSelection(int start, int end, string direction)
    {
        var length = Value.Length;
        start = Math.Min(start, length);
        end = Math.Min(end, length);
        if (end < start)
        {
            end = start;
        }

        var state = FormState;
        var changed = state.SelectionStart != start || state.SelectionEnd != end || state.SelectionDirection != direction;
        state.SelectionStart = start;
        state.SelectionEnd = end;
        state.SelectionDirection = direction;
        if (changed)
        {
            QueueSelectEvent();
        }
    }

    // The standard queues a task that sends the event.
    private void QueueSelectEvent() => OwnerDocument?.Microtasks.Enqueue(() => DispatchTrustedEvent(new Event("select", new EventInit { Bubbles = true })));

    /// <summary>Selects all the text of the control (the standard's <c>select</c>); nothing happens for a control with no text selection.</summary>
    public void SelectText()
    {
        if (!HasTextSelection)
        {
            return;
        }

        var state = FormState;
        var end = Value.Length;
        var changed = state.SelectionStart != 0 || state.SelectionEnd != end || state.SelectionDirection != "none";
        state.SelectionStart = 0;
        state.SelectionEnd = end;
        state.SelectionDirection = "none";
        if (changed)
        {
            QueueSelectEvent();
        }
    }

    /// <summary>Selects the text from <paramref name="start"/> to <paramref name="end"/> (the standard's <c>setSelectionRange</c>); both are held to the length of the text.</summary>
    /// <param name="start">the first selected index</param>
    /// <param name="end">the index after the last selected one</param>
    /// <param name="direction"><c>forward</c>, <c>backward</c> or <c>none</c></param>
    /// <exception cref="DomException">the control has no text selection (<see cref="DomException.InvalidStateError"/>)</exception>
    public void SetSelectionRange(int start, int end, string direction = "none")
    {
        RequireSelectable();
        ChangeSelection(Math.Max(start, 0), Math.Max(end, 0), DirectionOf(direction));
    }

    /// <summary>Replaces the selected text with <paramref name="replacement"/> and selects the end of it (the standard's <c>setRangeText</c> with no range).</summary>
    /// <param name="replacement">the new text</param>
    /// <exception cref="DomException">the control has no text selection (<see cref="DomException.InvalidStateError"/>)</exception>
    public void SetRangeText(string replacement)
    {
        RequireSelectable();
        var state = FormState;
        ReplaceRange(replacement, state.SelectionStart, state.SelectionEnd, SelectionMode.Preserve);
    }

    /// <summary>Replaces the text from <paramref name="start"/> to <paramref name="end"/> with <paramref name="replacement"/> (the standard's <c>setRangeText</c>) and leaves the selection as <paramref name="mode"/> says.</summary>
    /// <param name="replacement">the new text</param>
    /// <param name="start">the first replaced index</param>
    /// <param name="end">the index after the last replaced one</param>
    /// <param name="mode">what becomes of the selection</param>
    /// <exception cref="DomException">the control has no text selection (<see cref="DomException.InvalidStateError"/>), or <paramref name="start"/> is after <paramref name="end"/> (<see cref="DomException.IndexSizeError"/>)</exception>
    public void SetRangeText(string replacement, int start, int end, SelectionMode mode = SelectionMode.Preserve)
    {
        RequireSelectable();
        if (start > end)
        {
            throw new DomException(DomException.IndexSizeError, "The start index is greater than the end index.");
        }

        ReplaceRange(replacement, Math.Max(start, 0), Math.Max(end, 0), mode);
    }

    private void ReplaceRange(string replacement, int start, int end, SelectionMode mode)
    {
        replacement ??= string.Empty;
        var value = Value;
        start = Math.Min(start, value.Length);
        end = Math.Min(end, value.Length);
        var state = FormState;
        int oldStart = state.SelectionStart, oldEnd = state.SelectionEnd, oldLength = end - start;
        Value = string.Concat(value.AsSpan(0, start), replacement, value.AsSpan(end));
        var newEnd = start + replacement.Length;
        var delta = replacement.Length - oldLength;
        switch (mode)
        {
            case SelectionMode.Select:
                state.SelectionStart = start;
                state.SelectionEnd = newEnd;
                break;
            case SelectionMode.Start:
                state.SelectionStart = state.SelectionEnd = start;
                break;
            case SelectionMode.End:
                state.SelectionStart = state.SelectionEnd = newEnd;
                break;
            default:
                var newStart = oldStart;
                var newEndMoved = oldEnd;
                if (newStart > end)
                {
                    newStart += delta;
                }
                else if (newStart > start)
                {
                    newStart = start;
                }

                if (newEndMoved > end)
                {
                    newEndMoved += delta;
                }
                else if (newEndMoved > start)
                {
                    newEndMoved = newEnd;
                }

                state.SelectionStart = newStart;
                state.SelectionEnd = newEndMoved;
                break;
        }

        state.SelectionDirection = "none";
    }
}
