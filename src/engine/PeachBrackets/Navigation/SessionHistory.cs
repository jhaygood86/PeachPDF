using System;
using System.Collections.Generic;

namespace PeachBrackets.Navigation;

/// <summary>One entry of a <see cref="SessionHistory"/>: an address and the state a page stored with it.</summary>
public sealed class HistoryEntry
{
    internal HistoryEntry(Uri address, object? state)
    {
        Address = address;
        State = state;
    }

    /// <summary>The address the entry is for.</summary>
    public Uri Address { get; internal set; }

    /// <summary>What the page stored with the entry (<c>history.state</c>), or null.</summary>
    public object? State { get; internal set; }

    /// <summary>The unique key of the entry in its history, which stays the same when the entry is replaced.</summary>
    public int Key { get; internal init; }
}

/// <summary>What <see cref="SessionHistory.Traversed"/> reports: the entry the history was on and the one it is on now.</summary>
/// <param name="From">the entry before the traversal</param>
/// <param name="To">the entry after it</param>
public sealed record HistoryTraversal(HistoryEntry From, HistoryEntry To)
{
    /// <summary>Whether the two entries differ only in their fragment, which is a <c>hashchange</c> as well as a <c>popstate</c>.</summary>
    public bool FragmentOnly =>
        string.Equals(From.Address.GetLeftPart(UriPartial.Query), To.Address.GetLeftPart(UriPartial.Query), StringComparison.Ordinal)
        && !string.Equals(From.Address.Fragment, To.Address.Fragment, StringComparison.Ordinal);
}

/// <summary>
/// The session history of a document: the addresses it has been at, in order, and which one it is at now. Adding an entry drops the entries after the current one, as in a
/// browser; <see cref="Go"/> moves along the list without loading anything, and reports the move through <see cref="Traversed"/> so the host (or a script host, for
/// <c>popstate</c> and <c>hashchange</c>) can follow.
/// </summary>
public sealed class SessionHistory
{
    private readonly List<HistoryEntry> _entries = [];
    private int _nextKey;

    /// <summary>Makes a history of one entry.</summary>
    /// <param name="address">the address the document is at</param>
    /// <exception cref="ArgumentNullException"><paramref name="address"/> is null</exception>
    public SessionHistory(Uri address)
    {
        ArgumentNullException.ThrowIfNull(address);
        _entries.Add(new HistoryEntry(address, null) { Key = _nextKey++ });
    }

    /// <summary>The number of entries.</summary>
    public int Length => _entries.Count;

    /// <summary>The position of the current entry.</summary>
    public int Index { get; private set; }

    /// <summary>The entry the document is at.</summary>
    public HistoryEntry Current => _entries[Index];

    /// <summary>The entries, oldest first.</summary>
    public IReadOnlyList<HistoryEntry> Entries => _entries;

    /// <summary>Whether <see cref="Go"/> can move back.</summary>
    public bool CanGoBack => Index > 0;

    /// <summary>Whether <see cref="Go"/> can move forward.</summary>
    public bool CanGoForward => Index < _entries.Count - 1;

    /// <summary>Raised when <see cref="Go"/> (or <see cref="Back"/>, <see cref="Forward"/>) moved to another entry.</summary>
    public event Action<HistoryTraversal>? Traversed;

    /// <summary>Adds an entry after the current one, dropping any that came after it, and moves to it.</summary>
    /// <param name="address">the entry's address</param>
    /// <param name="state">what to store with it</param>
    /// <returns>the new entry</returns>
    /// <exception cref="ArgumentNullException"><paramref name="address"/> is null</exception>
    public HistoryEntry PushState(Uri address, object? state = null)
    {
        ArgumentNullException.ThrowIfNull(address);
        _entries.RemoveRange(Index + 1, _entries.Count - Index - 1);
        var entry = new HistoryEntry(address, state) { Key = _nextKey++ };
        _entries.Add(entry);
        Index = _entries.Count - 1;
        return entry;
    }

    /// <summary>Changes the address and state of the current entry.</summary>
    /// <param name="address">the entry's new address</param>
    /// <param name="state">what to store with it</param>
    /// <returns>the entry</returns>
    /// <exception cref="ArgumentNullException"><paramref name="address"/> is null</exception>
    public HistoryEntry ReplaceState(Uri address, object? state = null)
    {
        ArgumentNullException.ThrowIfNull(address);
        var entry = Current;
        entry.Address = address;
        entry.State = state;
        return entry;
    }

    /// <summary>Moves along the list by <paramref name="delta"/> entries.</summary>
    /// <param name="delta">how far: negative goes back</param>
    /// <returns>the entry moved to, or null when the move is none (zero) or beyond the list</returns>
    public HistoryEntry? Go(int delta)
    {
        var target = (long)Index + delta;
        if (delta == 0 || target < 0 || target >= _entries.Count)
            return null;

        var from = Current;
        Index = (int)target;
        Traversed?.Invoke(new HistoryTraversal(from, Current));
        return Current;
    }

    /// <summary>Moves back one entry.</summary>
    /// <returns>the entry moved to, or null at the first entry</returns>
    public HistoryEntry? Back() => Go(-1);

    /// <summary>Moves forward one entry.</summary>
    /// <returns>the entry moved to, or null at the last entry</returns>
    public HistoryEntry? Forward() => Go(1);
}
