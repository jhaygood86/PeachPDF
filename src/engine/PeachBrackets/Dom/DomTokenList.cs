using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;

namespace PeachBrackets.Dom;

/// <summary>The tokens of an attribute whose value is a list separated by white space, such as <c>class</c> (the standard's <see href="https://developer.mozilla.org/docs/Web/API/DOMTokenList">DOMTokenList</see>). It is live: it reads and writes the attribute.</summary>
public sealed class DomTokenList : IReadOnlyList<string>
{
    private static readonly char[] AsciiWhitespace = [' ', '\t', '\n', '\f', '\r'];

    private readonly Element _owner;

    internal DomTokenList(Element owner, string attribute)
    {
        _owner = owner;
        Attribute = attribute;
    }

    /// <summary>The name of the attribute the list is of.</summary>
    public string Attribute { get; }

    /// <summary>The attribute's value as written (empty when there is none). Setting it sets the attribute.</summary>
    public string Value
    {
        get => _owner.GetAttribute(Attribute) ?? string.Empty;
        set => _owner.SetAttribute(Attribute, value ?? string.Empty);
    }

    private List<string> Tokens()
    {
        var tokens = new List<string>();
        foreach (var token in (_owner.GetAttribute(Attribute) ?? string.Empty).Split(AsciiWhitespace, StringSplitOptions.RemoveEmptyEntries))
        {
            if (!tokens.Contains(token))
            {
                tokens.Add(token);
            }
        }

        return tokens;
    }

    // The update steps: the attribute is written back as the tokens, unless there is neither an attribute nor a token.
    private void Save(List<string> tokens)
    {
        if (tokens.Count == 0 && !_owner.HasAttribute(Attribute))
        {
            return;
        }

        _owner.SetAttribute(Attribute, string.Join(' ', tokens));
    }

    private static string Valid(string token)
    {
        ArgumentNullException.ThrowIfNull(token);
        if (token.Length == 0)
        {
            throw new DomException(DomException.SyntaxError, "The token must not be empty.");
        }

        if (token.IndexOfAny(AsciiWhitespace) >= 0)
        {
            throw new DomException(DomException.InvalidCharacterError, "The token must not have white space.");
        }

        return token;
    }

    /// <summary>How many tokens there are.</summary>
    public int Length => Tokens().Count;

    /// <inheritdoc/>
    public int Count => Length;

    /// <inheritdoc/>
    [System.Runtime.CompilerServices.IndexerName("TokenAt")]
    public string this[int index] => Tokens()[index];

    /// <summary>The token at an index, or null when there is none.</summary>
    /// <param name="index">the index</param>
    /// <returns>the token, or null</returns>
    public string? Item(int index)
    {
        var tokens = Tokens();
        return index >= 0 && index < tokens.Count ? tokens[index] : null;
    }

    /// <summary>Whether the list has the token.</summary>
    /// <param name="token">the token</param>
    /// <returns>whether it has</returns>
    public bool Contains(string token) => Tokens().Contains(token);

    /// <summary>Adds tokens that are not there. All are checked before any is added.</summary>
    /// <param name="tokens">the tokens</param>
    /// <exception cref="DomException">a token is empty (<see cref="DomException.SyntaxError"/>) or has white space (<see cref="DomException.InvalidCharacterError"/>)</exception>
    public void Add(params string[] tokens)
    {
        var valid = tokens.Select(Valid).ToList();
        var current = Tokens();
        foreach (var token in valid)
        {
            if (!current.Contains(token))
            {
                current.Add(token);
            }
        }

        Save(current);
    }

    /// <summary>Takes tokens out. All are checked before any is removed.</summary>
    /// <param name="tokens">the tokens</param>
    /// <exception cref="DomException">a token is empty (<see cref="DomException.SyntaxError"/>) or has white space (<see cref="DomException.InvalidCharacterError"/>)</exception>
    public void Remove(params string[] tokens)
    {
        var valid = tokens.Select(Valid).ToList();
        var current = Tokens();
        current.RemoveAll(valid.Contains);
        Save(current);
    }

    /// <summary>Adds the token when it is not there and removes it when it is, or as <paramref name="force"/> says.</summary>
    /// <param name="token">the token</param>
    /// <param name="force">true to make sure it is there, false to make sure it is not; null to flip it</param>
    /// <returns>whether the list has the token afterwards</returns>
    public bool Toggle(string token, bool? force = null)
    {
        Valid(token);
        var current = Tokens();
        if (current.Contains(token))
        {
            if (force == true)
            {
                return true;
            }

            current.Remove(token);
            Save(current);
            return false;
        }

        if (force == false)
        {
            return false;
        }

        current.Add(token);
        Save(current);
        return true;
    }

    /// <summary>Puts a token in place of another: the first of the two in the list takes the new one and any other copy goes.</summary>
    /// <param name="token">the token to replace</param>
    /// <param name="newToken">the token that takes its place</param>
    /// <returns>whether the list had <paramref name="token"/></returns>
    public bool Replace(string token, string newToken)
    {
        Valid(token);
        Valid(newToken);
        var current = Tokens();
        if (!current.Contains(token))
        {
            return false;
        }

        var first = current.FindIndex(t => t == token || t == newToken);
        current[first] = newToken;
        var kept = new List<string>();
        for (var i = 0; i < current.Count; i++)
        {
            if (i == first || (current[i] != token && current[i] != newToken))
            {
                kept.Add(current[i]);
            }
        }

        Save(kept);
        return true;
    }

    private string[]? SupportedTokens() => (_owner.IsHtmlElement ? _owner.LocalName : null, Attribute) switch
    {
        ("a" or "area" or "form", "rel") => ["noopener", "noreferrer", "opener"],
        ("link", "rel") => ["modulepreload", "preload", "preconnect", "dns-prefetch", "prefetch", "stylesheet", "icon", "alternate", "canonical", "manifest"],
        ("iframe", "sandbox") => ["allow-downloads", "allow-forms", "allow-modals", "allow-orientation-lock", "allow-pointer-lock", "allow-popups", "allow-popups-to-escape-sandbox", "allow-presentation", "allow-same-origin", "allow-scripts", "allow-top-navigation", "allow-top-navigation-by-user-activation", "allow-top-navigation-to-custom-protocols"],
        _ => null,
    };

    /// <summary>Whether the attribute defines a set of tokens that <see cref="Supports"/> can check.</summary>
    public bool HasSupportedTokens => SupportedTokens() is not null;

    /// <summary>Whether the token is one the attribute defines (the standard's <c>supports</c>).</summary>
    /// <param name="token">the token</param>
    /// <returns>whether it is supported</returns>
    /// <exception cref="InvalidOperationException">the attribute defines no tokens (<see cref="HasSupportedTokens"/> is false)</exception>
    public bool Supports(string token)
    {
        ArgumentNullException.ThrowIfNull(token);
        var supported = SupportedTokens() ?? throw new InvalidOperationException($"The {Attribute} attribute has no supported tokens.");
        return supported.Contains(token.ToLowerInvariant());
    }

    /// <summary>The attribute's value as written.</summary>
    public override string ToString() => Value;

    /// <inheritdoc/>
    public IEnumerator<string> GetEnumerator() => Tokens().GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

public partial class Element
{
    private Dictionary<string, DomTokenList>? _tokenLists;

    /// <summary>The tokens of the <c>class</c> attribute (the standard's <c>classList</c>): one live object for as long as the element lives.</summary>
    public DomTokenList ClassList => GetTokenList("class");

    /// <summary>The tokens of an attribute (the standard's <c>relList</c>, <c>sandbox</c>... are this for <c>rel</c>, <c>sandbox</c>...): one live object for each attribute, for as long as the element lives.</summary>
    /// <param name="attribute">the attribute's name</param>
    /// <returns>the list</returns>
    public DomTokenList GetTokenList(string attribute)
    {
        ArgumentNullException.ThrowIfNull(attribute);
        _tokenLists ??= [];
        if (!_tokenLists.TryGetValue(attribute, out var list))
        {
            _tokenLists[attribute] = list = new DomTokenList(this, attribute);
        }

        return list;
    }
}
