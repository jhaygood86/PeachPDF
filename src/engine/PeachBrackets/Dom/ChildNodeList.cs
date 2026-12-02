using System.Collections;
using System.Collections.Generic;

namespace PeachBrackets.Dom;

/// <summary>
/// The children of one node: a list that counts its own changes, so what is derived from it (the sibling index the structural
/// selectors answer from) knows exactly when it has gone stale instead of having to check.
/// </summary>
internal sealed class ChildNodeList : IReadOnlyList<Node>
{
    private readonly List<Node> _items = [];

    /// <summary>Changes by one for every insertion and removal, so two reads with the same version saw the same list.</summary>
    internal int Version { get; private set; }

    public int Count => _items.Count;

    public Node this[int index] => _items[index];

    internal int IndexOf(Node node) => _items.IndexOf(node);

    internal void Add(Node node)
    {
        _items.Add(node);
        Version++;
    }

    internal void Insert(int index, Node node)
    {
        _items.Insert(index, node);
        Version++;
    }

    internal bool Remove(Node node)
    {
        var removed = _items.Remove(node);
        if (removed) Version++;
        return removed;
    }

    public List<Node>.Enumerator GetEnumerator() => _items.GetEnumerator();

    IEnumerator<Node> IEnumerable<Node>.GetEnumerator() => _items.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => _items.GetEnumerator();
}
