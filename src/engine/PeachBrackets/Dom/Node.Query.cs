using PeachBrackets.Html;
using System;
using System.Collections.Generic;
using System.Linq;

namespace PeachBrackets.Dom;

// Selectors on the DOM (DOM Standard, "ParentNode" and "Element": querySelector, querySelectorAll, matches, closest), answered by the engine the cascade matches with.
internal static class DomQuery
{
    internal static Element? First(Node scope, string selectors)
    {
        ArgumentNullException.ThrowIfNull(selectors);
        return Guard(() => ElementQuery.QuerySelector(scope, selectors) as Element);
    }

    internal static IReadOnlyList<Element> All(Node scope, string selectors)
    {
        ArgumentNullException.ThrowIfNull(selectors);
        return Guard(() => (IReadOnlyList<Element>)[.. ElementQuery.QuerySelectorAll(scope, selectors).OfType<Element>()])!;
    }

    internal static bool Matches(Element element, string selectors)
    {
        ArgumentNullException.ThrowIfNull(selectors);
        return Guard(() => ElementQuery.Matches(element, selectors));
    }

    internal static Element? Closest(Element element, string selectors)
    {
        ArgumentNullException.ThrowIfNull(selectors);
        return Guard(() => ElementQuery.Closest(element, selectors) as Element);
    }

    // A selector that does not parse is the standard's SyntaxError.
    private static T Guard<T>(Func<T> query)
    {
        try
        {
            return query();
        }
        catch (ArgumentException error)
        {
            throw new DomException(DomException.SyntaxError, error.Message);
        }
    }
}

public partial class Element
{
    /// <summary>The first element below this one that the selector list matches, or null.</summary>
    /// <param name="selectors">a selector list</param>
    /// <exception cref="DomException">the selector is not valid (<see cref="DomException.SyntaxError"/>)</exception>
    public Element? QuerySelector(string selectors) => DomQuery.First(this, selectors);

    /// <summary>The elements below this one that the selector list matches, in document order.</summary>
    /// <param name="selectors">a selector list</param>
    /// <exception cref="DomException">the selector is not valid (<see cref="DomException.SyntaxError"/>)</exception>
    public IReadOnlyList<Element> QuerySelectorAll(string selectors) => DomQuery.All(this, selectors);

    /// <summary>Whether the selector list matches this element.</summary>
    /// <param name="selectors">a selector list</param>
    /// <exception cref="DomException">the selector is not valid (<see cref="DomException.SyntaxError"/>)</exception>
    public bool Matches(string selectors) => DomQuery.Matches(this, selectors);

    /// <summary>The closest element at or above this one that the selector list matches, or null.</summary>
    /// <param name="selectors">a selector list</param>
    /// <exception cref="DomException">the selector is not valid (<see cref="DomException.SyntaxError"/>)</exception>
    public Element? Closest(string selectors) => DomQuery.Closest(this, selectors);
}

public sealed partial class Document
{
    /// <summary>The first element of the document that the selector list matches, or null.</summary>
    /// <param name="selectors">a selector list</param>
    /// <exception cref="DomException">the selector is not valid (<see cref="DomException.SyntaxError"/>)</exception>
    public Element? QuerySelector(string selectors) => DomQuery.First(this, selectors);

    /// <summary>The elements of the document that the selector list matches, in document order.</summary>
    /// <param name="selectors">a selector list</param>
    /// <exception cref="DomException">the selector is not valid (<see cref="DomException.SyntaxError"/>)</exception>
    public IReadOnlyList<Element> QuerySelectorAll(string selectors) => DomQuery.All(this, selectors);
}

public partial class DocumentFragment
{
    /// <summary>The first element of the fragment that the selector list matches, or null.</summary>
    /// <param name="selectors">a selector list</param>
    /// <exception cref="DomException">the selector is not valid (<see cref="DomException.SyntaxError"/>)</exception>
    public Element? QuerySelector(string selectors) => DomQuery.First(this, selectors);

    /// <summary>The elements of the fragment that the selector list matches, in document order.</summary>
    /// <param name="selectors">a selector list</param>
    /// <exception cref="DomException">the selector is not valid (<see cref="DomException.SyntaxError"/>)</exception>
    public IReadOnlyList<Element> QuerySelectorAll(string selectors) => DomQuery.All(this, selectors);
}
