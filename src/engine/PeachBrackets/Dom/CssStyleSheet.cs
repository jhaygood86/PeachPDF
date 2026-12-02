using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using PeachBrackets.Css;
using PeachBrackets.Html.Parse;

namespace PeachBrackets.Dom;

/// <summary>What <see cref="CssStyleSheet"/> is made with (the standard's <c>CSSStyleSheetInit</c>).</summary>
public sealed class CssStyleSheetInit
{
    /// <summary>The media the sheet applies to, as a media query list; empty for all.</summary>
    public string Media { get; init; } = string.Empty;

    /// <summary>Whether the sheet starts disabled.</summary>
    public bool Disabled { get; init; }
}

/// <summary>
/// A style sheet, the standard's <see href="https://developer.mozilla.org/docs/Web/API/CSSStyleSheet">CSSStyleSheet</see>: a list of rules that can be read and changed. A sheet that is made with the constructor is a constructed sheet,
/// which a document or a shadow root can adopt (<see cref="Document.AdoptedStyleSheets"/>); the sheet of a <c>style</c> element is <see cref="Element.Sheet"/>. A change to a sheet in use styles the document again.
/// </summary>
public sealed class CssStyleSheet
{
    private static readonly ConditionalWeakTable<Stylesheet, CssStyleSheet> Owners = new();

    private Stylesheet _inner;
    private MediaList? _media;
    private readonly List<WeakReference<Node>> _adopters = [];

    /// <summary>Makes an empty constructed sheet.</summary>
    /// <param name="options">what the sheet applies to, or null for everything</param>
    public CssStyleSheet(CssStyleSheetInit? options = null) : this(CssParser.ParseStyleSheet(string.Empty), null)
    {
        Disabled = options?.Disabled ?? false;
        if (!string.IsNullOrWhiteSpace(options?.Media))
        {
            Media.MediaText = options.Media;
        }

        IsConstructed = true;
    }

    internal CssStyleSheet(Stylesheet inner, Element? ownerNode)
    {
        _inner = inner;
        OwnerNode = ownerNode;
        Owners.AddOrUpdate(inner, this);
    }

    internal static CssStyleSheet? Of(Stylesheet? inner) => inner is not null && Owners.TryGetValue(inner, out var sheet) ? sheet : null;

    internal bool IsConstructed { get; }

    /// <summary>Whether a change was made through this object (what the cascade then reads is the sheet's own text).</summary>
    internal bool Modified { get; private set; }

    /// <summary>The element whose sheet this is (a <c>style</c> element), or null for a constructed sheet.</summary>
    public Element? OwnerNode { get; }

    /// <summary>Always null: a sheet is never the sheet of an <c>@import</c> here.</summary>
    public CssStyleSheet? ParentStyleSheet => null;

    /// <summary>Always null: see <see cref="ParentStyleSheet"/>.</summary>
    public CssRule? OwnerRule => null;

    /// <summary>Where the sheet came from, or null (a constructed sheet and an inline one have none).</summary>
    public string? Href => null;

    /// <summary>The <c>title</c> of the owner element, or null.</summary>
    public string? Title => OwnerNode?.GetAttribute("title");

    /// <summary>Always <c>text/css</c>.</summary>
    public string Type => "text/css";

    /// <summary>Whether the sheet is left out of the cascade.</summary>
    public bool Disabled
    {
        get => _disabled;
        set
        {
            if (_disabled == value)
            {
                return;
            }

            _disabled = value;
            Changed();
        }
    }

    private bool _disabled;

    /// <summary>The media the sheet applies to.</summary>
    public MediaList Media => _media ??= new MediaList(this, new Css.MediaList(StylesheetParser.Default));

    /// <summary>The rules of the sheet, in order.</summary>
    public CssRuleList CssRules => new(this, () => _inner.Rules);

    /// <summary>The same as <see cref="CssRules"/>, as old code has it.</summary>
    public CssRuleList Rules => CssRules;

    internal Stylesheet Inner => _inner;

    private static DomException Refused(ParseException error) => error.Message switch
    {
        "Invalid index" => new DomException(DomException.IndexSizeError, "The index is larger than the number of rules."),
        var message when message.StartsWith("Cannot ", StringComparison.Ordinal) => new DomException(DomException.HierarchyRequestError, message),
        var message => new DomException(DomException.SyntaxError, message),
    };

    /// <summary>Parses a rule and puts it in the sheet.</summary>
    /// <param name="rule">the rule as CSS text</param>
    /// <param name="index">where to put it: 0 is first, the number of rules is last</param>
    /// <returns>the index</returns>
    /// <exception cref="DomException">the text is not one rule (<see cref="DomException.SyntaxError"/>), the index is too large (<see cref="DomException.IndexSizeError"/>), or the rule cannot go there (<see cref="DomException.HierarchyRequestError"/>)</exception>
    public int InsertRule(string rule, int index = 0)
    {
        ArgumentNullException.ThrowIfNull(rule);
        CssRule.CheckIsOneRule(rule);
        try
        {
            if (IsConstructed && rule.TrimStart().StartsWith("@import", StringComparison.OrdinalIgnoreCase))
            {
                throw new DomException(DomException.SyntaxError, "@import rules are not allowed in a constructed style sheet.");
            }

            _inner.Insert(rule, index);
        }
        catch (ParseException error)
        {
            throw Refused(error);
        }

        Changed();
        return index;
    }

    /// <summary>Takes a rule out of the sheet.</summary>
    /// <param name="index">the rule's index</param>
    /// <exception cref="DomException">there is no such rule (<see cref="DomException.IndexSizeError"/>)</exception>
    public void DeleteRule(int index)
    {
        try
        {
            _inner.RemoveAt(index);
        }
        catch (ParseException error)
        {
            throw Refused(error);
        }

        Changed();
    }

    /// <summary>Gives the sheet the rules of a text, in place of all its own. A constructed sheet drops <c>@import</c> rules.</summary>
    /// <param name="text">the CSS</param>
    public void ReplaceSync(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (!IsConstructed)
        {
            throw new DomException(DomException.NotAllowedError, "Only a constructed style sheet can be replaced.");
        }

        var parsed = CssParser.ParseStyleSheet(text);
        foreach (var import in parsed.Rules.OfType<ImportRule>().ToArray())
        {
            parsed.Rules.Remove(import);
        }

        _inner = parsed;
        Owners.AddOrUpdate(parsed, this);
        Changed();
    }

    /// <summary>The same as <see cref="ReplaceSync"/>, finished when it returns.</summary>
    /// <param name="text">the CSS</param>
    /// <returns>a task with this sheet</returns>
    /// <exception cref="DomException">the sheet is not a constructed one (<see cref="DomException.NotAllowedError"/>)</exception>
    public Task<CssStyleSheet> Replace(string text)
    {
        ReplaceSync(text);
        return Task.FromResult(this);
    }

    /// <summary>The sheet as CSS text.</summary>
    public string ToCssText()
    {
        var text = _inner.ToCss();
        return Media.Length > 0 ? "@media " + Media.MediaText + " {\n" + text + "\n}" : text;
    }

    internal void AddAdopter(Node node)
    {
        _adopters.RemoveAll(each => !each.TryGetTarget(out _));
        if (!_adopters.Any(each => each.TryGetTarget(out var target) && ReferenceEquals(target, node)))
        {
            _adopters.Add(new WeakReference<Node>(node));
        }
    }

    internal void RemoveAdopter(Node node) => _adopters.RemoveAll(each => !each.TryGetTarget(out var target) || ReferenceEquals(target, node));

    /// <summary>A change was made: the documents that use the sheet are told, so they are styled again.</summary>
    internal void Changed()
    {
        Modified = true;
        foreach (var reference in _adopters.ToArray())
        {
            if (reference.TryGetTarget(out var node))
            {
                (node as Document ?? node.OwnerDocument)?.NoteChanged();
            }
        }

        OwnerNode?.OwnerDocument?.NoteChanged();
    }
}

/// <summary>The style sheets of a document, in tree order (the standard's <c>StyleSheetList</c>): live.</summary>
public sealed class StyleSheetList : IReadOnlyList<CssStyleSheet>
{
    private readonly Func<IReadOnlyList<CssStyleSheet>> _source;

    internal StyleSheetList(Func<IReadOnlyList<CssStyleSheet>> source) => _source = source;

    /// <summary>How many sheets there are.</summary>
    public int Length => _source().Count;

    /// <inheritdoc/>
    public int Count => Length;

    /// <inheritdoc/>
    [IndexerName("SheetAt")]
    public CssStyleSheet this[int index] => _source()[index];

    /// <summary>The sheet at an index, or null.</summary>
    /// <param name="index">the index</param>
    /// <returns>the sheet, or null</returns>
    public CssStyleSheet? Item(int index)
    {
        var sheets = _source();
        return index >= 0 && index < sheets.Count ? sheets[index] : null;
    }

    /// <inheritdoc/>
    public IEnumerator<CssStyleSheet> GetEnumerator() => _source().GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>A list of media queries (the standard's <c>MediaList</c>), as a sheet or a rule has one.</summary>
public sealed class MediaList : IReadOnlyList<string>
{
    private readonly CssStyleSheet? _sheet;
    private readonly Css.MediaList _inner;

    internal MediaList(CssStyleSheet? sheet, Css.MediaList inner)
    {
        _sheet = sheet;
        _inner = inner;
    }

    /// <summary>How many queries there are.</summary>
    public int Length => _inner.Length;

    /// <inheritdoc/>
    public int Count => Length;

    /// <inheritdoc/>
    [IndexerName("MediumAt")]
    public string this[int index] => _inner[index];

    /// <summary>The query at an index, or null.</summary>
    /// <param name="index">the index</param>
    /// <returns>the query, or null</returns>
    public string? Item(int index) => index >= 0 && index < Length ? _inner[index] : null;

    /// <summary>The list as text. Setting it replaces the queries.</summary>
    public string MediaText
    {
        get => _inner.MediaText;
        set
        {
            try
            {
                _inner.MediaText = value ?? string.Empty;
            }
            catch (ParseException)
            {
                _inner.MediaText = "not all";
            }

            _sheet?.Changed();
        }
    }

    /// <summary>Adds a query, unless the list has it.</summary>
    /// <param name="medium">the query</param>
    public void AppendMedium(string medium)
    {
        ArgumentNullException.ThrowIfNull(medium);
        try
        {
            if (!_inner.Media.Any(each => string.Equals(each.ToCss(), medium.Trim(), StringComparison.OrdinalIgnoreCase)))
            {
                _inner.Add(medium);
            }
        }
        catch (ParseException)
        {
            return;
        }

        _sheet?.Changed();
    }

    /// <summary>Takes a query out, when the list has it.</summary>
    /// <param name="medium">the query</param>
    public void DeleteMedium(string medium)
    {
        ArgumentNullException.ThrowIfNull(medium);
        try
        {
            _inner.Remove(medium);
        }
        catch (ParseException)
        {
            return;
        }

        _sheet?.Changed();
    }

    /// <summary>The list as text.</summary>
    public override string ToString() => MediaText;

    /// <inheritdoc/>
    public IEnumerator<string> GetEnumerator() => _inner.Media.Select(each => each.ToCss()).ToList().GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>The rules of a sheet or of a rule that holds rules, in order (the standard's <c>CSSRuleList</c>): live.</summary>
public sealed class CssRuleList : IReadOnlyList<CssRule>
{
    private readonly CssStyleSheet _sheet;
    private readonly Func<IEnumerable<IRule>> _source;

    internal CssRuleList(CssStyleSheet sheet, Func<IEnumerable<IRule>> source)
    {
        _sheet = sheet;
        _source = source;
    }

    /// <summary>How many rules there are.</summary>
    public int Length => _source().Count();

    /// <inheritdoc/>
    public int Count => Length;

    /// <inheritdoc/>
    [IndexerName("RuleAt")]
    public CssRule this[int index] => CssRule.For((Rule)_source().ElementAt(index), _sheet);

    /// <summary>The rule at an index, or null.</summary>
    /// <param name="index">the index</param>
    /// <returns>the rule, or null</returns>
    public CssRule? Item(int index) => _source().ElementAtOrDefault(index) is Rule rule ? CssRule.For(rule, _sheet) : null;

    /// <inheritdoc/>
    public IEnumerator<CssRule> GetEnumerator() => _source().OfType<Rule>().Select(rule => CssRule.For(rule, _sheet)).ToList().GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
