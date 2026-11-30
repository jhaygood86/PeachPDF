using System;
using System.Collections.Generic;
using System.Linq;
using PeachBrackets.Html.Parse;

namespace PeachBrackets.Dom;

public abstract partial class Node
{
    private List<CssStyleSheet>? _adoptedSheets;

    // The constructed sheets adopted onto this document or shadow root; the same list is returned each time it is read, so a script cannot change it behind the document's back.
    private IReadOnlyList<CssStyleSheet> GetAdoptedSheets() => _adoptedSheets is null ? [] : [.. _adoptedSheets];

    private void SetAdoptedSheets(IEnumerable<CssStyleSheet> sheets)
    {
        ArgumentNullException.ThrowIfNull(sheets);
        var list = sheets.ToList();
        foreach (var sheet in list)
        {
            ArgumentNullException.ThrowIfNull(sheet);
            if (!sheet.IsConstructed)
            {
                throw new DomException(DomException.NotAllowedError, "Only a constructed style sheet can be adopted.");
            }
        }

        foreach (var old in _adoptedSheets ?? [])
        {
            old.RemoveAdopter(this);
        }

        _adoptedSheets = list.Count == 0 ? null : list;
        foreach (var sheet in list)
        {
            sheet.AddAdopter(this);
        }

        (this as Document ?? OwnerDocument)?.NoteChanged();
    }

    /// <summary>The CSS text of the constructed style sheets adopted onto a document or shadow root, which style it after its own sheets; null for none.</summary>
    internal IReadOnlyList<string>? AdoptedStyleSheetTexts =>
        _adoptedSheets is null ? null : [.. _adoptedSheets.Where(sheet => !sheet.Disabled).Select(sheet => sheet.ToCssText())];

    internal IReadOnlyList<CssStyleSheet> SheetsOfElementsBelow()
    {
        var sheets = new List<CssStyleSheet>();
        foreach (var element in Descendants().OfType<Element>())
        {
            if (element.Sheet is { } sheet)
            {
                sheets.Add(sheet);
            }
        }

        return sheets;
    }

    private IEnumerable<Node> Descendants()
    {
        foreach (var child in ChildNodes)
        {
            yield return child;
            foreach (var inner in child.Descendants())
            {
                yield return inner;
            }
        }
    }

    /// <summary>Sets the adopted sheets of a document or shadow root: the standard's <c>adoptedStyleSheets</c>.</summary>
    internal void AdoptSheets(IEnumerable<CssStyleSheet> sheets) => SetAdoptedSheets(sheets);

    internal IReadOnlyList<CssStyleSheet> AdoptedSheets => GetAdoptedSheets();
}

public sealed partial class Document
{
    /// <summary>
    /// The constructed style sheets adopted onto the document, which style it after its own sheets, in order (the standard's <c>adoptedStyleSheets</c>). Setting it replaces them all. A change to an adopted sheet
    /// styles the document again.
    /// </summary>
    /// <exception cref="DomException">a sheet is not a constructed one (<see cref="DomException.NotAllowedError"/>)</exception>
    public IReadOnlyList<CssStyleSheet> AdoptedStyleSheets
    {
        get => AdoptedSheets;
        set => AdoptSheets(value);
    }

    /// <summary>The style sheets of the document's <c>style</c> elements, in tree order (the standard's <c>styleSheets</c>): live. The sheet of a <c>link</c> is not among them, as it is loaded by the host.</summary>
    public StyleSheetList StyleSheets => new(SheetsOfElementsBelow);
}

public sealed partial class ShadowRoot
{
    /// <summary>The constructed style sheets adopted onto the shadow root (see <see cref="Document.AdoptedStyleSheets"/>).</summary>
    public IReadOnlyList<CssStyleSheet> AdoptedStyleSheets
    {
        get => AdoptedSheets;
        set => AdoptSheets(value);
    }

    /// <summary>The style sheets of the shadow root's <c>style</c> elements, in tree order.</summary>
    public StyleSheetList StyleSheets => new(SheetsOfElementsBelow);
}

public partial class Element
{
    private (string Text, CssStyleSheet Sheet)? _sheet;

    /// <summary>The style sheet of a <c>style</c> element that is in a tree, made from its text (the standard's <c>sheet</c>); null for any other element. A new sheet is made when the text changes.</summary>
    public CssStyleSheet? Sheet
    {
        get
        {
            if (!IsHtmlElement || LocalName != "style" || !IsConnected)
            {
                return null;
            }

            var text = TextContent ?? string.Empty;
            if (_sheet is { } cached && cached.Text == text)
            {
                return cached.Sheet;
            }

            var sheet = new CssStyleSheet(CssParser.ParseStyleSheet(text), this);
            _sheet = (text, sheet);
            return sheet;
        }
    }

    /// <summary>The text the cascade reads for this <c>style</c> element when its sheet was changed through the style sheet object, which is not the text of the element; null otherwise.</summary>
    internal string? SheetOverrideText => _sheet is { Sheet.Modified: true } cached && cached.Text == (TextContent ?? string.Empty) ? cached.Sheet.ToCssText() : null;
}
