using PeachBrackets.Html.Dom;
using PeachBrackets.Html.Updates;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace PeachBrackets;

public sealed partial class HtmlDocument
{
    // The elements that hold a single run of text and are block boxes the rules do not look into: a text box in them is set to the new text and its words made again.
    private static readonly HashSet<string> ProbeTextOwners = [with(StringComparer.OrdinalIgnoreCase),
        "div", "p", "h1", "h2", "h3", "h4", "h5", "h6", "td", "th", "dd", "dt", "section", "article", "header", "footer", "main", "nav", "aside", "blockquote", "figcaption", "address",
    ];

    // The elements a block's boxes may be made again around, and the ones that matter to an attribute change: no element that plays a video or a frame, takes its content
    // from elsewhere (q, details, template, slot...), is a canvas or a formula, or numbers anything but a list.
    private static readonly HashSet<string> ProbeContentElements = [with(StringComparer.OrdinalIgnoreCase),
        "div", "p", "span", "a", "b", "i", "em", "strong", "u", "s", "small", "sub", "sup", "code", "mark", "abbr", "cite", "q", "br", "hr", "h1", "h2", "h3", "h4", "h5", "h6",
        "ul", "ol", "li", "dl", "dd", "dt", "blockquote", "section", "article", "header", "footer", "nav", "main", "aside", "address", "figcaption",
        "script", "title", "meta", "base", "bdi", "bdo", "time", "kbd", "samp", "var", "dfn", "ins", "del", "figure", "noscript", "template",
    ];

    // Besides those: tables, images, and the controls of a form. The boxes of these are the load's, made by the same builder.
    private static readonly HashSet<string> ProbeRichElements = [with(StringComparer.OrdinalIgnoreCase),
        "table", "caption", "colgroup", "col", "thead", "tbody", "tfoot", "tr", "td", "th", "img", "input", "button", "select", "option", "optgroup", "textarea", "label",
        "fieldset", "legend", "svg", "form",
    ];

    // What an inline graphic may hold: shapes and text and what they are painted with, none that reads another part of the document (use, image, foreignObject, style, script).
    private static readonly HashSet<string> ProbeGraphicElements = [with(StringComparer.OrdinalIgnoreCase),
        "svg", "g", "path", "rect", "circle", "ellipse", "line", "polyline", "polygon", "text", "tspan", "defs", "linearGradient", "radialGradient", "stop", "clipPath", "title", "desc",
    ];

    // Players, frames, canvases, plug-ins and formulas: each is a box the builder makes of its element, like an image.
    private static readonly HashSet<string> ProbeMediaElements = [with(StringComparer.OrdinalIgnoreCase),
        "video", "audio", "source", "track", "iframe", "canvas", "object", "embed", "param", "math",
    ];

    // Whether the change being applied added, took out or changed an element that holds style sheets: one in the new content is then one the sheets are collected from.
    private bool _sheetsChanged;

    // Whether some :has() rule is asked of an element that is in the document, before the change or after it.
    private bool _hasMatchable;

    /// <summary>The selectors of the author rules that use <c>:has()</c>.</summary>
    internal IReadOnlyCollection<(string Compound, string Subject)> ProbeHasCompounds => _container.CssData?.HasCompounds ?? [];

    /// <summary>Set by the caller that knows it: the elements every <c>:has()</c> selector matches are the same as before the change, so none of the rules changes what it styles.</summary>
    internal bool ProbeHasOutcomesUnchanged { get; set; }
    private string? _hasMatchableRule;

    private bool HasMatchable(PeachBrackets.Html.CssData cssData, IReadOnlyList<PeachBrackets.Dom.Element> changed)
    {
        if (cssData.HasSubjectTags is not { Count: > 0 } pairs)
            return false;

        // A :has() rule matches only where an element it is asked of and one it asks for both are: what is named is looked for in the boxes (the document as it was, with
        // the attributes it has now) and in what was added.
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (subject, argument) in pairs)
        {
            keys.Add(subject);
            if (argument is not null)
                keys.Add(argument);
        }

        // The outcome of :has() on an element changes only when what it asks for is added, taken out or changed under it: so what it asks for is looked for in the region
        // the change is in (the boxes the elements have now, which are the old content, and the DOM under them, which is the new), and who it is asked of anywhere.
        var found = new HashSet<string>(StringComparer.Ordinal);
        if (_container.Root is { } root)
            FromBoxes(root, keys, found);

        var inChange = new HashSet<string>(StringComparer.Ordinal);
        foreach (var element in changed)
        {
            FromElements(element, keys, found);
            FromElements(element, keys, inChange);
            if (BoxOfElement(element) is { } box)
                FromBoxes(box, keys, inChange);
        }

        foreach (var pair in pairs)
        {
            if (found.Contains(pair.Subject) && (pair.Argument is null || inChange.Contains(pair.Argument)))
            {
                _hasMatchableRule = $"{pair.Subject}:has({pair.Argument})";
                return true;
            }
        }

        return false;

        static void Note(PeachBrackets.Dom.Element element, HashSet<string> keys, HashSet<string> found)
        {
            var classes = keys.Any(key => key[0] == '.') ? element.ClassName.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries) : [];
            foreach (var key in keys)
            {
                if (key[0] switch
                {
                    '.' => classes.Contains(key[1..], StringComparer.Ordinal),
                    '#' => string.Equals(element.Id, key[1..], StringComparison.Ordinal),
                    _ => string.Equals(element.LocalName, key, StringComparison.OrdinalIgnoreCase),
                })
                    found.Add(key);
            }
        }

        static void FromElements(PeachBrackets.Dom.Element element, HashSet<string> keys, HashSet<string> found)
        {
            Note(element, keys, found);
            foreach (var child in element.ChildNodes)
            {
                if (child is PeachBrackets.Dom.Element childElement)
                    FromElements(childElement, keys, found);
            }
        }

        static void FromBoxes(CssBox box, HashSet<string> keys, HashSet<string> found)
        {
            if (box.HtmlTag?.Node is { } node)
                Note(node, keys, found);

            foreach (var child in box.Boxes)
                FromBoxes(child, keys, found);
        }
    }

    private const string SvgNamespace = "http://www.w3.org/2000/svg";
    private const string MathNamespace = "http://www.w3.org/1998/Math/MathML";

    private static bool IsRemadeTag(string name) => ProbeContentElements.Contains(name) || ProbeRichElements.Contains(name) || ProbeGraphicElements.Contains(name) || ProbeMediaElements.Contains(name);

    // The elements whose children changed, in document order: each has its text set or the boxes of the block that holds it made again.
    private async ValueTask<bool> ApplyContentsAsync(IReadOnlyList<PeachBrackets.Dom.Element> changed, List<PeachBrackets.Dom.Element> remade, PeachBrackets.Html.CssData cssData)
    {
        // A host's tree is flat in the boxes (its slots hold what is assigned to them), so what changes in or under one is made again from the block the outermost host is in.
        var elevated = new List<PeachBrackets.Dom.Element>();
        foreach (var element in changed)
        {
            var target = OutsideHosts(element);
            if (target is null)
                return Refuse("a shadow host has no parent element to remake");

            if (!elevated.Contains(target))
                elevated.Add(target);
        }

        // An owner under another is made again with it, unless the other only had boxes added among those it holds (see _rebuildKeptChildren): then the boxes of the
        // owner under it are as they were, and its own change is still to be applied.
        var owners = elevated.ToList();
        owners.Sort((a, b) => a.CompareDocumentPosition(b) is var position && (position & 4) != 0 ? -1 : (position & 2) != 0 ? 1 : 0);

        foreach (var element in owners)
        {
            if (remade.Any(block => block.Contains(element)))
                continue;

            if (BoxOfElement(element) is not { HtmlTag: { } tag } box)
                return Refuse($"<{element.LocalName}> has no box in the copy");

            // The text of a style or a script is not laid out: its box is given the new text, and the style sheets are collected again from it when it is one.
            if (tag.Name is "style" or "script" or "title" && box.Boxes.All(child => child.HtmlTag is null))
            {
                box.Boxes.Clear();
                _container.BuildContentsFromSource(element, box);
                continue;
            }

            if (ApplyText(box, cssData))
                continue;

            if (tag.SourceOrdinal >= 0 && await RebuildContentsAsync(tag.SourceOrdinal, box, cssData))
            {
                if (!_rebuildKeptChildren)
                    remade.Add(element);

                continue;
            }

            // An inline's text runs into what is around it (white space collapses across it), so what is made again is the block that holds it.
            if (!box.IsInline)
                return false;

            var block = box.ParentBox;
            while (block is { IsInline: true } or { HtmlTag: null })
                block = block.ParentBox;

            if (block is not { HtmlTag: { Node: { } blockElement, SourceOrdinal: >= 0 } blockTag })
                return Refuse("an inline has no block around it");

            if (!await RebuildContentsAsync(blockTag.SourceOrdinal, block, cssData))
                return false;

            if (!_rebuildKeptChildren)
                remade.Add(blockElement);
        }

        return true;
    }

    // The element whose children are to be made again for a change to the children of this one: itself, or, when it is a host or in the tree of one (shadow or light), the
    // parent of the outermost host. Null when there is none.
    private static PeachBrackets.Dom.Element? OutsideHosts(PeachBrackets.Dom.Element element)
    {
        PeachBrackets.Dom.Element? outermost = null;
        for (PeachBrackets.Dom.Node? node = element; node is not null; node = node is PeachBrackets.Dom.ShadowRoot root ? root.Host : node.ParentNode)
        {
            if (node is PeachBrackets.Dom.Element { AttachedShadowRoot: not null } host)
                outermost = host;
        }

        return outermost is null ? element : outermost.ParentNode as PeachBrackets.Dom.Element;
    }

    // The box that was made of an element, the first when it has several (a split inline, a repeated group). The boxes are walked once for each state of the tree.
    private PeachBrackets.Html.Dom.CssBox? BoxOfElement(PeachBrackets.Dom.Element element)
    {
        var root = _container.Root;
        if (root is null)
            return null;

        if (!ReferenceEquals(_elementBoxesRoot, root) || _elementBoxes is null)
        {
            var map = new Dictionary<PeachBrackets.Dom.Element, CssBox>(ReferenceEqualityComparer.Instance);
            IndexElements(root, map);
            _elementBoxes = map;
            _elementBoxesRoot = root;
        }

        return _elementBoxes.TryGetValue(element, out var box) ? box : null;
    }

    private Dictionary<PeachBrackets.Dom.Element, PeachBrackets.Html.Dom.CssBox>? _elementBoxes;
    private PeachBrackets.Html.Dom.CssBox? _elementBoxesRoot;

    private static void IndexElements(CssBox box, Dictionary<PeachBrackets.Dom.Element, CssBox> map)
    {
        if (box.HtmlTag is { Node: { } element })
            map.TryAdd(element, box);

        if (box.ShadowRoot is { } shadow)
        {
            foreach (var child in shadow.Root.Boxes)
                IndexElements(child, map);
        }

        foreach (var child in box.Boxes)
            IndexElements(child, map);

        if (box is CssBoxMath math)
        {
            foreach (var child in math.ElementBoxes)
                IndexElements(child, map);
        }
    }

    // The attributes of a plain element that only the rules and the presentational translation read: not the ones that change what boxes there are or what is in them.
    private static bool IsProbeAttribute(string name) =>
        name.StartsWith("data-", StringComparison.OrdinalIgnoreCase) || name.StartsWith("aria-", StringComparison.OrdinalIgnoreCase)
        || name.Equals("id", StringComparison.OrdinalIgnoreCase) || name.Equals("title", StringComparison.OrdinalIgnoreCase) || name.Equals("role", StringComparison.OrdinalIgnoreCase)
        || name.Equals("tabindex", StringComparison.OrdinalIgnoreCase) || name.Equals("hidden", StringComparison.OrdinalIgnoreCase) || name.Equals("align", StringComparison.OrdinalIgnoreCase)
        || name.Equals("width", StringComparison.OrdinalIgnoreCase) || name.Equals("height", StringComparison.OrdinalIgnoreCase) || name.Equals("bgcolor", StringComparison.OrdinalIgnoreCase)
        || name.Equals("href", StringComparison.OrdinalIgnoreCase) || name.Equals("target", StringComparison.OrdinalIgnoreCase) || name.Equals("name", StringComparison.OrdinalIgnoreCase);

    // An element that holds one text node, in a block that holds one text box: the box is set to the new text and its words made again.
    private static bool ApplyText(CssBox owner, PeachBrackets.Html.CssData cssData)
    {
        if (cssData.ReadsText || cssData.HasFirstLineRules || owner.HtmlTag is not { Node: { } element } tag)
            return false;

        var content = element.ChildNodes.Where(c => c is not PeachBrackets.Dom.Comment).ToList();
        if (content.Count != 1 || content[0] is not PeachBrackets.Dom.Text { Data: { } text })
            return false;

        // Only text that every layer treats the same without the arrays the load resolved per character (bidi, script, joining): plain ASCII in a left-to-right box.
        if (owner.TreeScope is not null || !ProbeTextOwners.Contains(tag.Name)
            || owner.IsInline || owner.IsPseudoElement || owner.Boxes.Count != 1 || owner.Boxes[0] is not { } child || child.GetType() != typeof(CssBox)
            || child.HtmlTag is not null || child.IsPseudoElement || child.Text is not { Length: > 0 } old || child.PreservesSpaces || child.PreservesBreaks
            || owner.Direction.Value == PeachBrackets.Css.DirectionMode.Rtl || text.Length == 0 || !IsPlain(text) || !IsPlain(old)
            || string.IsNullOrWhiteSpace(text) || string.IsNullOrWhiteSpace(old))
            return false;

        child.Text = text;
        child.BidiLevels = null;
        child.CharScripts = null;
        child.JoiningForms = null;
        child.UseCategories = null;
        child.KhmerCategories = null;
        child.LeadingWhitespaceCollapsed = false;
        child.ParseToWords();
        InteractionRestyler.InvalidatePaintCaches(child);
        return true;

        static bool IsPlain(string s)
        {
            foreach (var c in s)
            {
                if (c >= (char)0x7f || c < ' ' && c is not ((char)9 or (char)10 or (char)13))
                    return false;
            }

            return true;
        }
    }

    // The boxes under a block are made again from the DOM and put in its place, the elements after them numbered anew. What is refused is what reaches beyond the block:
    // a rule that ties an element to the rest of the document, a block that sits in an inline, content the builder does not make the same way, a shadow host that the
    // block is in, or boxes it already holds that something else keeps.
    // Whether the last block made again kept the boxes it had and had others made among them, so what is under it is not made again with it.
    private bool _rebuildKeptChildren;

    private async ValueTask<bool> RebuildContentsAsync(int ordinal, CssBox owner, PeachBrackets.Html.CssData cssData)
    {
        _rebuildKeptChildren = false;
        if (cssData.SharesDocumentState)
            return Refuse("a rule ties elements to the rest of the document (footnotes, page floats, running elements, strings, container queries)");

        if (cssData.ReadsText || cssData.HasFirstLineRules)
            return Refuse("a rule reads the text of elements (:empty, ::first-letter, ::first-line)");

        if (cssData.ReadsStyleAttributeOrHas)
            return Refuse($"a rule reads the style attribute or uses :has(): {cssData.ReadsStyleSelector}");

        if (_hasMatchable)
            return Refuse($"a rule uses :has() and the document has an element it is asked of and one it asks for ({_hasMatchableRule})");

        if (_container.AnimationClock is not null)
            return Refuse("the document is animated");

        if (owner.HtmlTag is not { Node: { } element } tag)
            return Refuse("the block has no element");

        if (owner.TreeScope is not null || owner.ShadowRoot is not null || owner.AssignedSlot is not null)
            return Refuse($"<{tag.Name}> is in or holds a shadow tree");

        if (owner.GetType() != typeof(CssBox) || owner.IsInline || owner.IsPseudoElement || owner.IsInlineBoxSplitByBlock)
            return Refuse($"<{tag.Name}> is not a plain block box");

        var display = owner.DerivedStyle.ActualDisplay;
        if (!((ProbeContentElements.Contains(tag.Name) || tag.Name == "body") && display == PeachBrackets.Css.Keywords.Block
              || tag.Name == "head" && display == PeachBrackets.Css.Keywords.None
              || tag.Name is "td" or "th" && display == PeachBrackets.Css.Keywords.TableCell))
            return Refuse($"<{tag.Name}> with display {display} is not a block whose content is made again");

        // A spanner (column-span: all) is hoisted by the builder out of the blocks it is in to sit between the columns of the container, and a block's boxes made again
        // would leave it where it was made: what is in a multi-column container is made again with the whole container.
        for (var columns = owner; columns is not null; columns = columns.ParentBox)
        {
            if (columns.EstablishesMultiColumnContext)
                return Refuse($"<{tag.Name}> is in a multi-column container, whose column spanners are hoisted out of the blocks they are in");
        }

        for (var ancestor = owner.ParentBox; ancestor is not null; ancestor = ancestor.ParentBox)
        {
            if (ancestor.IsInline || ancestor.IsDisplayContentsShell || ancestor.TreeScope is not null || ancestor.ShadowRoot is not null || ancestor.AssignedSlot is not null)
                return Refuse($"<{tag.Name}> is inside an inline, a shell or a shadow host");
        }

        // What is under it now: only boxes of the kinds the builder makes from the elements above, and the elements numbered after the owner's. What follows it is the first
        // number in the tree beyond it: an inline graphic's elements are numbered and then not kept as boxes, so they are not counted by what is left.
        var existing = new HashSet<PeachBrackets.Dom.Element>();
        var shells = new HashSet<CssBox>();
        if (CollectContentBoxes(owner, existing, shells) is { } oldReason)
            return Refuse(oldReason);

        if (_container.Root is not { } documentRoot)
            return Refuse("the document has no boxes");

        var firstAfter = FirstOrdinalAfter(documentRoot, owner, ordinal);

        // What will be: elements of the kinds above in the HTML namespace (a graphic's in the SVG one), a shadow tree made of the same, and an li only in a list.
        var elements = 0;
        if (ArePlainContents(element, existing, ref elements) is { } newReason)
            return Refuse(newReason);

        if (elements > 5000)
            return Refuse("more than 5000 elements are made again");

        // What a script adds among the children there are (after the last, most often) is the commonest change of all, and the whole block is not made again for it.
        if (TryInsert(owner, element, ordinal, firstAfter, existing, cssData, documentRoot) is not null)
        {
            _rebuildKeptChildren = true;
            if (cssData.UsesCounters)
                PeachBrackets.Html.Parse.DomParser.RefreshGeneratedContent(documentRoot);

            _ordinalBoxes = null;
            _ordinalRoot = null;
            _elementBoxes = null;
            _elementBoxesRoot = null;
            return true;
        }

        var oldCount = firstAfter == int.MaxValue ? 0 : firstAfter - (ordinal + 1);
        _container.DisplayContentsShells.RemoveAll(shells.Contains);
        var newCount = await new PeachBrackets.Html.Parse.DomParser(_container.CssParser).RebuildContentsAsync(_container, owner, ordinal + 1);

        if (firstAfter != int.MaxValue && newCount != oldCount)
            ShiftOrdinals(documentRoot, owner, firstAfter, newCount - oldCount);

        // What is numbered or nested by an author's rules has other numbers after what was added or taken out.
        if (cssData.UsesCounters)
            PeachBrackets.Html.Parse.DomParser.RefreshGeneratedContent(documentRoot);

        _ordinalBoxes = null;
        _ordinalRoot = null;
        _elementBoxes = null;
        _elementBoxesRoot = null;
        return true;
    }

    /// <summary>Why the copy of the document that scripts' layout reads are answered from was last made again instead of brought up to date, or null.</summary>
    internal string? ProbeRefusal { get; private set; }

    // The elements an element and what is under it come to in the numbering of the load, which counts every element in the DOM order (those of an inline graphic too, though the
    // boxes of those are dropped): the element, its shadow tree, then its children. A template's content is not made into boxes, so it is not counted.
    private static int CountElements(PeachBrackets.Dom.Element element)
    {
        var count = 1;
        if (element.AttachedShadowRoot is { } shadow)
        {
            foreach (var child in shadow.ChildNodes)
            {
                if (child is PeachBrackets.Dom.Element shadowChild)
                    count += CountElements(shadowChild);
            }
        }

        foreach (var child in element.ChildNodes)
        {
            if (child is PeachBrackets.Dom.Element childElement)
                count += CountElements(childElement);
        }

        return count;
    }

    /// <summary>
    /// When the children of the element are the ones its boxes hold with a run of others among them (after the last, before the first, between two): makes the boxes of the
    /// others and leaves the rest alone. Null when it is not that (the caller makes the boxes of the whole element again, which is the answer for anything else), else how many
    /// elements it numbered.
    /// </summary>
    private int? TryInsert(CssBox owner, PeachBrackets.Dom.Element element, int ordinal, int firstAfter, HashSet<PeachBrackets.Dom.Element> existing, PeachBrackets.Html.CssData cssData, CssBox documentRoot)
    {
        // The boxes there are: each a block-level one of an element, none a text or an anonymous box, a generated one or a shell. They are the children of the element in order.
        var old = owner.Boxes.ToList();
        var oldElementBoxes = new List<CssBox>(old.Count);
        var topBoxes = new List<CssBox>(old.Count);
        var elements = new List<PeachBrackets.Dom.Element>(old.Count);
        foreach (var top in old)
        {
            // White space left between the children of a box that is not laid out (a head's) is nothing the new boxes depend on.
            if (top.HtmlTag is null && top.Text is not null && string.IsNullOrWhiteSpace(top.Text) && top.Boxes.Count == 0 && !top.IsPseudoElement)
                continue;

            // The block the load puts around a block-level image or graphic stands for the element inside it.
            var box = top;
            var wrapped = false;
            if (top.HtmlTag is null && top.IsReplacedBlockWrapper && top.Boxes.Count == 1 && top.Boxes[0].HtmlTag?.Node is not null)
            {
                box = top.Boxes[0];
                wrapped = true;
            }

            if (box.GetType() == typeof(CssBox) || box is CssBoxImage or CssBoxSvg or CssBoxFormField or CssBoxFrame or CssBoxCanvas or CssBoxObject or CssBoxVideo or CssBoxMath)
            {
                if (box.HtmlTag?.Node is { } child && (wrapped || !box.IsInline) && !box.IsPseudoElement && !box.IsDisplayContentsShell && box.AssignedSlot is null)
                {
                    elements.Add(child);
                    oldElementBoxes.Add(box);
                    topBoxes.Add(top);
                    continue;
                }
            }

            return null;
        }

        if (elements.Count == 0)
            return null;

        // The DOM has them in that order, with only white space and comments among them, and one run of others: where it starts and ends, and no text in it.
        var nodes = element.ChildNodes;
        var seen = 0;
        var runStart = -1;
        var runEnd = -1;
        var beforeRun = 0;
        for (var i = 0; i < nodes.Count; i++)
        {
            if (nodes[i] is PeachBrackets.Dom.Element child)
            {
                if (seen < elements.Count && ReferenceEquals(child, elements[seen]))
                {
                    seen++;
                    continue;
                }

                // Not the next of the ones there are: part of the run, which must not have one of those in it.
                if (runStart < 0)
                {
                    runStart = i;
                    beforeRun = seen;
                }
                else if (seen != beforeRun)
                {
                    return null;
                }

                runEnd = i + 1;
            }
            else if (nodes[i] is PeachBrackets.Dom.Text text && !string.IsNullOrWhiteSpace(text.Data))
            {
                // Text makes an inline box of its own, which is not made here.
                return null;
            }
        }

        if (seen != elements.Count || runStart < 0)
            return null;

        // What stands where the new children go is read by rules that depend on position, which they would change for the children there are now: only an element such a rule can be
        // asked of is in danger.
        var atEnd = beforeRun == elements.Count;
        if (cssData.SiblingRulesMayReach(element, elements, atEnd))
            return null;

        // The numbers of the elements there are must be the ones the DOM order gives them, so that what is added takes the ones after those before it.
        var running = ordinal + 1;
        var startNew = -1;
        for (var i = 0; i < oldElementBoxes.Count; i++)
        {
            if (i == beforeRun)
                startNew = running;

            var count = CountElements(elements[i]);
            if (oldElementBoxes[i].HtmlTag!.SourceOrdinal != running)
                return null;

            running += count;
        }

        if (startNew < 0)
            startNew = running;

        if (firstAfter != int.MaxValue && firstAfter != running)
            return null;

        // What is added is of the kinds the boxes can be made of in place, and has as many elements as the numbering will count.
        var added = 0;
        if (ArePlainContents(element, existing, ref added, from: runStart, to: runEnd) is not null || added == 0 || added > 5000)
            return null;

        var expected = 0;
        for (var i = runStart; i < runEnd; i++)
        {
            if (nodes[i] is not PeachBrackets.Dom.Element runElement)
                continue;

            expected += CountElements(runElement);
        }

        // Where in the boxes: after the box of the element before the run, or before that of the first after it.
        var insertAt = beforeRun > 0 ? old.IndexOf(topBoxes[beforeRun - 1]) + 1 : old.IndexOf(topBoxes[0]);
        var oldCount = old.Count;
        using var activity = EngineTelemetry.Source.StartActivity("probe.insert");
        _container.BuildContentsFromSource(element, owner, runStart, runEnd);
        var number = new PeachBrackets.Html.Parse.DomParser(_container.CssParser).InsertContents(_container, owner, oldCount, insertAt, startNew, expected);
        activity?.SetTag("kept", oldCount);
        activity?.SetTag("added", number);
        if (number < 0)
        {
            activity?.SetTag("refused", true);
            return null;
        }

        // What was numbered after the new elements, in the boxes there were and in the rest of the document, is numbered after them now.
        if (number > 0)
        {
            var placed = owner.Boxes.Count - oldCount;
            ShiftOrdinalsExcept(documentRoot, [.. owner.Boxes.Skip(insertAt).Take(placed)], startNew, number);
        }

        return number;
    }

    private static void ShiftOrdinalsExcept(CssBox box, List<CssBox> except, int from, int by)
    {
        foreach (var skipped in except)
        {
            if (ReferenceEquals(box, skipped))
                return;
        }

        if (box.HtmlTag is { } tag && tag.SourceOrdinal >= from)
            tag.SourceOrdinal += by;

        if (box.ShadowRoot is { } shadow)
        {
            foreach (var child in shadow.Root.Boxes)
                ShiftOrdinalsExcept(child, except, from, by);
        }

        foreach (var child in box.Boxes)
            ShiftOrdinalsExcept(child, except, from, by);

        if (box is CssBoxMath math)
        {
            foreach (var child in math.ElementBoxes)
                ShiftOrdinalsExcept(child, except, from, by);
        }
    }

    private bool Refuse(string why)
    {
        ProbeRefusal ??= why;
        return false;
    }

    // Null when the boxes under this one are all of kinds the builder makes from the elements it knows.
    private static string? CollectContentBoxes(CssBox box, HashSet<PeachBrackets.Dom.Element> existing, HashSet<CssBox> shells)
    {
        foreach (var child in box.Boxes)
        {
            if (child.GetType() != typeof(CssBox) && child is not (CssBoxMarker or CssBoxImage or CssBoxFormField or CssBoxSvg or CssBoxVideo or CssBoxFrame or CssBoxCanvas or CssBoxObject or CssBoxMath))
                return $"the block holds a {child.GetType().Name}";

            // A style element that is there is not made again with the rest: its rules are already in the cascade.
            if (child.HtmlTag is { } tag && (!(IsRemadeTag(tag.Name) || tag.Name is "style" or "link" or "slot") || tag.Node is null))
                return $"the block holds <{tag.Name}>";

            if (child.IsDisplayContentsShell)
                shells.Add(child);

            if (child.HtmlTag is { Node: { } known })
                existing.Add(known);

            if (CollectContentBoxes(child, existing, shells) is { } reason)
                return reason;
        }

        return null;
    }

    // The first number a box outside the owner has that is beyond the owner's own, or int.MaxValue when none is.
    private static int FirstOrdinalAfter(CssBox box, CssBox except, int ordinal)
    {
        if (ReferenceEquals(box, except))
            return int.MaxValue;

        var first = box.HtmlTag is { } tag && tag.SourceOrdinal > ordinal ? tag.SourceOrdinal : int.MaxValue;
        if (box.ShadowRoot is { } shadow)
        {
            foreach (var child in shadow.Root.Boxes)
                first = Math.Min(first, FirstOrdinalAfter(child, except, ordinal));
        }

        foreach (var child in box.Boxes)
            first = Math.Min(first, FirstOrdinalAfter(child, except, ordinal));

        if (box is CssBoxMath math)
        {
            foreach (var child in math.ElementBoxes)
                first = Math.Min(first, FirstOrdinalAfter(child, except, ordinal));
        }

        return first;
    }

    // Null when every element is one the builder makes the boxes of the same way as the load does.
    private string? ArePlainContents(PeachBrackets.Dom.Node parent, HashSet<PeachBrackets.Dom.Element> existing, ref int elements, bool inGraphic = false, bool inShadow = false, bool inMath = false, int from = 0, int to = -1)
    {
        IEnumerable<PeachBrackets.Dom.Node> children = parent.ChildNodes;
        if (from > 0)
            children = children.Skip(from);
        if (to >= 0)
            children = children.Take(to - from);

        foreach (var child in children)
        {
            if (child is not PeachBrackets.Dom.Element element)
                continue;

            // An svg element is a graphic whichever namespace it was made in: the builder makes the box from the tag name, as the load does (a script's createElement('svg')
            // is in the HTML namespace and is an svg box all the same).
            var graphic = inGraphic || element is { LocalName: "svg" } && (element.IsHtmlElement || element.NamespaceURI == SvgNamespace);
            var formula = inMath || element is { IsHtmlElement: false, NamespaceURI: MathNamespace, LocalName: "math" };
            var allowed = inMath
                ? element.NamespaceURI == MathNamespace && element.LocalName != "annotation-xml"
                : formula
                ? true
                : inGraphic
                ? (element.NamespaceURI == SvgNamespace || element.IsHtmlElement) && ProbeGraphicElements.Contains(element.LocalName)
                : graphic
                    ? element.NamespaceURI == SvgNamespace || element.IsHtmlElement && element.LocalName == "svg"
                    : element.IsHtmlElement && (ProbeContentElements.Contains(element.LocalName) || ProbeRichElements.Contains(element.LocalName) && element.LocalName != "svg"
                        || ProbeMediaElements.Contains(element.LocalName)
                        || element.LocalName is "style" or "link" && (inShadow || _sheetsChanged || existing.Contains(element)) || inShadow && element.LocalName == "slot");

            if (!allowed)
                return $"the content has <{element.LocalName}> ({(element.IsHtmlElement ? "html" : element.NamespaceURI)}{(inGraphic ? ", in a graphic" : "")})";

            if (element.LocalName == "li" && parent is not PeachBrackets.Dom.Element { LocalName: "ul" or "ol" })
                return "the content has an li outside a list";

            elements++;
            if (ArePlainContents(element, existing, ref elements, graphic, inShadow, formula) is { } reason)
                return reason;

            // A shadow tree is made of the same plain elements, and may carry its own style sheet; what it adopts is parsed with it.
            if (element.AttachedShadowRoot is { } shadow && ArePlainContents(shadow, existing, ref elements, false, true) is { } shadowReason)
                return shadowReason;
        }

        return null;
    }

    private static void ShiftOrdinals(CssBox box, CssBox except, int from, int by)
    {
        if (ReferenceEquals(box, except))
            return;

        if (box.HtmlTag is { } tag && tag.SourceOrdinal >= from)
            tag.SourceOrdinal += by;

        if (box.ShadowRoot is { } shadow)
        {
            foreach (var child in shadow.Root.Boxes)
                ShiftOrdinals(child, except, from, by);
        }

        foreach (var child in box.Boxes)
            ShiftOrdinals(child, except, from, by);

        if (box is CssBoxMath math)
        {
            foreach (var child in math.ElementBoxes)
                ShiftOrdinals(child, except, from, by);
        }
    }
}
