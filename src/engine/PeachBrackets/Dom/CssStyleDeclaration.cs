using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace PeachBrackets.Dom;

/// <summary>What a document asks of its host about style: whether a value is one a property takes, and what the cascade says a property of an element is. A document without a host accepts every value and knows no computed values.</summary>
public interface IDocumentStyleHost
{
    /// <summary>Whether the engine takes this value for the property: false only when it knows the property and the value is not one it accepts, as a style declaration that a browser drops.</summary>
    /// <param name="property">the property name</param>
    /// <param name="value">the value</param>
    /// <returns>true when it is, or may be, valid</returns>
    bool SupportsDeclaration(string property, string value);

    /// <summary>What the cascade says a property of an element is.</summary>
    /// <param name="element">the element</param>
    /// <param name="property">the property name, as written in CSS</param>
    /// <returns>the value, or null when there is none to give</returns>
    string? GetComputedValue(Element element, string property);
}

// The declarations of a style attribute, in order.
internal sealed class InlineDeclarations
{
    private readonly List<(string Name, string Value, bool Important)> _declarations = [];

    internal static InlineDeclarations Parse(string? text)
    {
        var style = new InlineDeclarations();
        if (string.IsNullOrWhiteSpace(text))
        {
            return style;
        }

        var depth = 0;
        var quote = '\0';
        var start = 0;
        for (var i = 0; i <= text.Length; i++)
        {
            var c = i < text.Length ? text[i] : ';';
            if (quote != '\0')
            {
                if (c == quote)
                {
                    quote = '\0';
                }
            }
            else if (c is '"' or '\'')
            {
                quote = c;
            }
            else if (c == '(')
            {
                depth++;
            }
            else if (c == ')' && depth > 0)
            {
                depth--;
            }
            else if (c == ';' && depth == 0)
            {
                style.AddDeclaration(text[start..i]);
                start = i + 1;
            }
        }

        return style;
    }

    private void AddDeclaration(string text)
    {
        var colon = text.IndexOf(':');
        if (colon <= 0)
        {
            return;
        }

        var name = text[..colon].Trim();
        var value = text[(colon + 1)..].Trim();
        var important = false;
        if (value.EndsWith("!important", StringComparison.OrdinalIgnoreCase))
        {
            important = true;
            value = value[..^"!important".Length].TrimEnd();
        }

        if (name.Length > 0 && value.Length > 0)
        {
            Set(name, value, important);
        }
    }

    internal int Count => _declarations.Count;

    internal string NameAt(int index) => _declarations[index].Name;

    internal string? Get(string name)
    {
        for (var i = _declarations.Count - 1; i >= 0; i--)
        {
            if (string.Equals(_declarations[i].Name, name, StringComparison.OrdinalIgnoreCase))
            {
                return _declarations[i].Value;
            }
        }

        return null;
    }

    internal bool IsImportant(string name) => _declarations.Exists(d => d.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && d.Important);

    internal void Set(string name, string value, bool important)
    {
        Remove(name);
        _declarations.Add((name, value, important));
    }

    internal string? Remove(string name)
    {
        var previous = Get(name);
        _declarations.RemoveAll(d => d.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        return previous;
    }

    public override string ToString()
    {
        var text = new StringBuilder();
        foreach (var (name, value, important) in _declarations)
        {
            if (text.Length > 0)
            {
                text.Append(' ');
            }

            text.Append(name).Append(": ").Append(value).Append(important ? " !important;" : ";");
        }

        return text.ToString();
    }
}

/// <summary>
/// A list of property declarations (the standard's <see href="https://developer.mozilla.org/docs/Web/API/CSSStyleDeclaration">CSSStyleDeclaration</see>): the <c>style</c> of an element, which is live and
/// reads and writes the element's <c>style</c> attribute, or the computed style of an element, which is read only.
/// </summary>
public sealed partial class CssStyleDeclaration : IReadOnlyList<string>
{
    private readonly Element? _inlineOwner;
    private readonly Element? _computedFor;
    private readonly PeachBrackets.Css.StyleDeclaration? _ruleStyle;
    private readonly PeachBrackets.Css.DeclarationRule? _ruleDescriptors;
    private readonly CssStyleSheet? _sheet;

    // The declarations of a style rule, a page rule or a keyframe: live, and a change styles the document again.
    internal CssStyleDeclaration(PeachBrackets.Css.StyleDeclaration inner, CssStyleSheet sheet)
    {
        _ruleStyle = inner;
        _sheet = sheet;
    }

    // The descriptors of a rule that has no style of its own (@font-face, @counter-style).
    internal CssStyleDeclaration(PeachBrackets.Css.DeclarationRule inner, CssStyleSheet sheet)
    {
        _ruleDescriptors = inner;
        _sheet = sheet;
    }

    internal CssStyleDeclaration(Element inlineOwner, bool computed)
    {
        if (computed)
        {
            _computedFor = inlineOwner;
        }
        else
        {
            _inlineOwner = inlineOwner;
        }
    }

    /// <summary>Whether the declaration cannot be changed (a computed style).</summary>
    public bool IsReadOnly => _computedFor is not null;

    private IDocumentStyleHost? Host => (_inlineOwner ?? _computedFor)?.OwnerDocument?.StyleHost;

    private InlineDeclarations Declarations => InlineDeclarations.Parse(_inlineOwner?.GetAttribute("style"));

    private void Save(InlineDeclarations declarations)
    {
        if (_inlineOwner is null)
        {
            return;
        }

        var text = declarations.ToString();
        if (text.Length == 0)
        {
            _inlineOwner.RemoveAttribute("style");
        }
        else
        {
            _inlineOwner.SetAttribute("style", text);
        }
    }

    /// <summary>How many declarations there are (none for a computed style).</summary>
    public int Length => _ruleStyle is not null ? _ruleStyle.Length : _ruleDescriptors is not null ? _ruleDescriptors.Length : _computedFor is not null ? 0 : Declarations.Count;

    /// <inheritdoc/>
    public int Count => Length;

    /// <inheritdoc/>
    [System.Runtime.CompilerServices.IndexerName("PropertyAt")]
    public string this[int index] => Item(index);

    /// <summary>The name of the property at an index, or the empty string.</summary>
    /// <param name="index">the index</param>
    /// <returns>the name</returns>
    public string Item(int index)
    {
        if (_ruleStyle is not null)
        {
            return index >= 0 && index < _ruleStyle.Length ? _ruleStyle[index] : string.Empty;
        }

        if (_ruleDescriptors is not null)
        {
            return _ruleDescriptors.Declarations.ElementAtOrDefault(index)?.Name ?? string.Empty;
        }

        if (_computedFor is not null)
        {
            return string.Empty;
        }

        var declarations = Declarations;
        return index < 0 || index >= declarations.Count ? string.Empty : declarations.NameAt(index);
    }

    /// <summary>The declarations as text. Setting it replaces them all (and removes the <c>style</c> attribute when it is empty).</summary>
    public string CssText
    {
        get => _ruleStyle is not null ? _ruleStyle.CssText : _ruleDescriptors is not null ? string.Join(' ', _ruleDescriptors.Declarations.Select(d => d.Name + ": " + d.Value + ";")) : _computedFor is not null ? string.Empty : Declarations.ToString();
        set
        {
            if (_ruleStyle is not null)
            {
                _ruleStyle.CssText = value ?? string.Empty;
                _sheet!.Changed();
                return;
            }

            if (_inlineOwner is null)
            {
                return;
            }

            if (string.IsNullOrWhiteSpace(value))
            {
                _inlineOwner.RemoveAttribute("style");
            }
            else
            {
                _inlineOwner.SetAttribute("style", value);
            }
        }
    }

    /// <summary>The value of a property, or the empty string.</summary>
    /// <param name="property">the property name, as written in CSS</param>
    /// <returns>the value</returns>
    public string GetPropertyValue(string property)
    {
        ArgumentNullException.ThrowIfNull(property);
        if (_ruleStyle is not null)
        {
            return _ruleStyle.GetPropertyValue(property) ?? string.Empty;
        }

        if (_ruleDescriptors is not null)
        {
            return _ruleDescriptors.GetPropertyValue(property) ?? string.Empty;
        }

        return _computedFor is not null
            ? Host?.GetComputedValue(_computedFor, property.ToLowerInvariant()) ?? string.Empty
            : Declarations.Get(property) ?? string.Empty;
    }

    /// <summary><c>important</c> when the declaration of the property has that priority, else the empty string.</summary>
    /// <param name="property">the property name</param>
    /// <returns>the priority</returns>
    public string GetPropertyPriority(string property)
    {
        ArgumentNullException.ThrowIfNull(property);
        if (_ruleStyle is not null)
        {
            return _ruleStyle.GetPropertyPriority(property) ?? string.Empty;
        }

        return _inlineOwner is not null && Declarations.IsImportant(property) ? "important" : string.Empty;
    }

    /// <summary>Sets a declaration, or removes it when the value is empty. A value the property does not take is dropped, and the declaration stays as it was.</summary>
    /// <param name="property">the property name, as written in CSS</param>
    /// <param name="value">the value</param>
    /// <param name="priority"><c>important</c> or the empty string</param>
    public void SetProperty(string property, string? value, string? priority = "")
    {
        ArgumentNullException.ThrowIfNull(property);
        if (_ruleStyle is not null || _ruleDescriptors is not null)
        {
            if (string.IsNullOrEmpty(value))
            {
                RemoveProperty(property);
                return;
            }

            if (_ruleStyle is not null)
            {
                _ruleStyle.SetProperty(property, value, string.IsNullOrEmpty(priority) ? null : priority);
            }
            else
            {
                _ruleDescriptors!.SetProperty(property, value);
            }

            _sheet!.Changed();
            return;
        }

        if (_inlineOwner is null)
        {
            return;
        }

        value ??= string.Empty;
        if (value.Length > 0 && Host is { } host && !host.SupportsDeclaration(property, value))
        {
            return;
        }

        var declarations = Declarations;
        if (value.Length == 0)
        {
            declarations.Remove(property);
        }
        else
        {
            declarations.Set(property, value, string.Equals(priority, "important", StringComparison.OrdinalIgnoreCase));
        }

        Save(declarations);
    }

    /// <summary>Removes a declaration.</summary>
    /// <param name="property">the property name</param>
    /// <returns>the value it had, or the empty string</returns>
    public string RemoveProperty(string property)
    {
        ArgumentNullException.ThrowIfNull(property);
        if (_ruleStyle is not null || _ruleDescriptors is not null)
        {
            var removed = (_ruleStyle is not null ? _ruleStyle.RemoveProperty(property) : _ruleDescriptors!.RemoveProperty(property)) ?? string.Empty;
            _sheet!.Changed();
            return removed;
        }

        if (_inlineOwner is null)
        {
            return string.Empty;
        }

        var declarations = Declarations;
        var previous = declarations.Remove(property);
        Save(declarations);
        return previous ?? string.Empty;
    }

    /// <summary>Whether the engine has this CSS property (a longhand it can lay out or paint by): what <c>"color" in getComputedStyle(element)</c> asks.</summary>
    /// <param name="property">the property name, as written in CSS</param>
    /// <returns>true when it has it</returns>
    public static bool KnowsProperty(string property)
    {
        ArgumentNullException.ThrowIfNull(property);
        return PeachBrackets.Html.Utils.CssPropertyRegistry.IsKnownProperty(property.Trim().ToLowerInvariant());
    }

    /// <summary>Turns a name as a script writes it into the CSS one: <c>backgroundColor</c> into <c>background-color</c>, <c>cssFloat</c> into <c>float</c>, <c>webkitFoo</c> into <c>-webkit-foo</c>.</summary>
    /// <param name="scriptName">the camel-case name</param>
    /// <returns>the CSS name</returns>
    public static string ToCssName(string scriptName)
    {
        ArgumentNullException.ThrowIfNull(scriptName);
        if (scriptName == "cssFloat")
        {
            return "float";
        }

        var text = new StringBuilder();
        foreach (var c in scriptName)
        {
            if (char.IsUpper(c))
            {
                text.Append('-').Append(char.ToLowerInvariant(c));
            }
            else
            {
                text.Append(c);
            }
        }

        var name = text.ToString();
        return name.StartsWith("webkit-", StringComparison.Ordinal) || name.StartsWith("moz-", StringComparison.Ordinal) || name.StartsWith("ms-", StringComparison.Ordinal) ? "-" + name : name;
    }

    /// <summary>The declarations as text.</summary>
    public override string ToString() => CssText;

    /// <inheritdoc/>
    public IEnumerator<string> GetEnumerator()
    {
        for (var i = 0; i < Length; i++)
        {
            yield return Item(i);
        }
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

public partial class Element
{
    private CssStyleDeclaration? _style;

    /// <summary>The element's inline style (the standard's <c>style</c>): live, reading and writing the <c>style</c> attribute. One object for as long as the element lives.</summary>
    public CssStyleDeclaration Style => _style ??= new CssStyleDeclaration(this, computed: false);
}

public sealed partial class Document
{
    /// <summary>What the document asks of its host about style: the validity of a declaration and the computed values. Null for a document with no host.</summary>
    public IDocumentStyleHost? StyleHost { get; set; }

    /// <summary>The layout container whose boxes are made from this document, or null when none is: what the selector services that depend on the page's state (an interaction, a container's size, the document mode) ask.</summary>
    internal PeachBrackets.Html.HtmlContainerInt? LayoutContainer { get; set; }

    /// <summary>The computed style of an element (the standard's <c>getComputedStyle</c>): read only, and it reads what the host's cascade says each time it is asked.</summary>
    /// <param name="element">the element</param>
    /// <returns>the style</returns>
    public CssStyleDeclaration GetComputedStyle(Element element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return new CssStyleDeclaration(element, computed: true);
    }
}
