using PeachBrackets.Css;
using PeachBrackets.Html;
using PeachBrackets.Html.Dom;
using PeachBrackets.Html.Parse;
using PeachBrackets.Html.Utils;
using System;
using System.Collections.Generic;
using System.Linq;

namespace PeachBrackets.ScriptHosting;

/// <summary>What a <see cref="ScriptNode"/> stands for.</summary>
public enum ScriptNodeKind
{
    /// <summary>The document itself: the parent of the <c>html</c> element.</summary>
    Document,

    /// <summary>An element.</summary>
    Element,

    /// <summary>A run of text.</summary>
    Text,

    /// <summary>A holder of nodes that is not in the tree: when it is inserted, its children are inserted in its place.</summary>
    Fragment,

    /// <summary>A comment.</summary>
    Comment,

    /// <summary>A processing instruction.</summary>
    ProcessingInstruction,

    /// <summary>A document type declaration.</summary>
    DocumentType,

    /// <summary>The root of a shadow tree: a holder of nodes like a fragment, attached to an element (its host) and not a child of it.</summary>
    ShadowRoot,
}

/// <summary>How a shadow root is made (<see cref="ScriptNode.AttachShadow"/>).</summary>
/// <param name="Closed">whether script outside the tree cannot reach it through the host</param>
/// <param name="DelegatesFocus">whether focusing the host's inside moves the focus to the first focusable part</param>
/// <param name="Clonable">whether cloning the host clones the tree</param>
/// <param name="Serializable">whether the tree is written out by <c>getHTML</c></param>
/// <param name="ManualSlotAssignment">whether slottables are assigned by script instead of by their <c>slot</c> attribute</param>
public readonly record struct ScriptShadowRootOptions(bool Closed = false, bool DelegatesFocus = false, bool Clonable = false, bool Serializable = false, bool ManualSlotAssignment = false);

/// <summary>What a node that is not an element, text or the document carries: kept beside the box that holds its place in the tree.</summary>
internal sealed class SpecialNode(ScriptNodeKind kind, string name, string data, string publicId = "", string systemId = "")
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<CssBox, SpecialNode> Table = new();

    public ScriptNodeKind Kind { get; } = kind;
    public string Name { get; } = name;
    public string Data { get; set; } = data;
    public string PublicId { get; } = publicId;
    public string SystemId { get; } = systemId;

    public static CssBox Create(SpecialNode info)
    {
        var box = new CssBox(null, null);
        Table.Add(box, info);
        return box;
    }

    public static SpecialNode? Of(CssBox box) => Table.TryGetValue(box, out var info) ? info : null;

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<CssBox, object> CData = new();

    public static void MarkCData(CssBox box) => CData.TryAdd(box, box);

    public static bool IsCData(CssBox box) => CData.TryGetValue(box, out _);
}

/// <summary>
/// One node of a document a <see cref="IScriptHost"/> is running scripts for: the document, an element or a run of text. It is the view of the tree a
/// script changes, with the operations the DOM gives a script (navigation, attributes, structure, text and markup, selectors).
/// </summary>
/// <remarks>
/// A node belongs to the <see cref="ScriptDocument"/> that made it, and there is one object for each node: two references to the same node are the same object.
/// Comments are not kept in the tree.
/// </remarks>
public sealed class ScriptNode
{
    private static readonly StylesheetParser SelectorParser = new();

    internal ScriptNode(ScriptDocument document, CssBox box)
    {
        OwnerDocument = document;
        Box = box;
    }

    internal CssBox Box { get; }

    /// <summary>The document the node belongs to.</summary>
    public ScriptDocument OwnerDocument { get; internal set; }

    /// <summary>What the node is.</summary>
    public ScriptNodeKind Kind =>
        Box.HtmlTag is not null ? ScriptNodeKind.Element
        : SpecialNode.Of(Box) is { } special ? special.Kind
        : Box.OwnedShadowRoot is not null ? ScriptNodeKind.ShadowRoot
        : ReferenceEquals(Box, OwnerDocument.RootBox) ? ScriptNodeKind.Document
        : Box.Text is null ? ScriptNodeKind.Fragment
        : ScriptNodeKind.Text;

    /// <summary>The element's name as the document spells it (<c>div</c>, <c>td</c>, <c>linearGradient</c>), or null for a node that is not an element.</summary>
    public string? TagName => Box.HtmlTag?.Name;

    /// <summary>The namespace of an element the parser made inside <c>math</c> or <c>svg</c> (foreign content): the MathML or SVG one. Null for an element in the HTML namespace.</summary>
    public string? ForeignNamespace
    {
        get
        {
            if (Kind != ScriptNodeKind.Element || Box.HtmlTag is not { } tag)
                return null;

            if (tag.Name.Equals("math", StringComparison.OrdinalIgnoreCase) && (Box.IsWithinForeignContent || Box is CssBoxMath))
                return "http://www.w3.org/1998/Math/MathML";
            if (tag.Name.Equals("svg", StringComparison.OrdinalIgnoreCase) && Box.IsWithinForeignContent)
                return "http://www.w3.org/2000/svg";
            if (!Box.IsWithinForeignContent)
                return null;

            for (var ancestor = Box.ParentBox; ancestor is not null; ancestor = ancestor.ParentBox)
            {
                var name = ancestor.HtmlTag?.Name;
                if (name is null)
                    continue;
                if (name.Equals("math", StringComparison.OrdinalIgnoreCase))
                    return "http://www.w3.org/1998/Math/MathML";
                if (name.Equals("svg", StringComparison.OrdinalIgnoreCase))
                    return "http://www.w3.org/2000/svg";
            }

            return null;
        }
    }

    /// <summary>The text of a text node, or null for any other node. Setting it changes the node's text.</summary>
    public string? Data
    {
        get => Kind switch
        {
            ScriptNodeKind.Text => Box.Text ?? string.Empty,
            ScriptNodeKind.Comment or ScriptNodeKind.ProcessingInstruction => SpecialNode.Of(Box)!.Data,
            _ => null,
        };
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            var before = Data;
            switch (Kind)
            {
                case ScriptNodeKind.Text:
                    Box.Text = value;
                    break;
                case ScriptNodeKind.Comment or ScriptNodeKind.ProcessingInstruction:
                    SpecialNode.Of(Box)!.Data = value;
                    break;
                default:
                    throw new InvalidOperationException("Only a text, comment or processing instruction node has data.");
            }

            OwnerDocument.NoteChanged();
            OwnerDocument.RaiseMutation(new ScriptMutation(ScriptMutationKind.CharacterData, this, OldValue: before));
        }
    }

    /// <summary>The name of a document type, or the target of a processing instruction; null for any other node.</summary>
    public string? Name => SpecialNode.Of(Box) is { Kind: ScriptNodeKind.DocumentType or ScriptNodeKind.ProcessingInstruction } special ? special.Name : null;

    /// <summary>The public identifier of a document type, or null.</summary>
    public string? PublicId => SpecialNode.Of(Box) is { Kind: ScriptNodeKind.DocumentType } special ? special.PublicId : null;

    /// <summary>The system identifier of a document type, or null.</summary>
    public string? SystemId => SpecialNode.Of(Box) is { Kind: ScriptNodeKind.DocumentType } special ? special.SystemId : null;

    /// <summary>Whether the node is a CDATA section: a text node an XML document marks as such.</summary>
    public bool IsCDataSection => Kind == ScriptNodeKind.Text && SpecialNode.IsCData(Box);

    /// <summary>Whether the node cannot have children: text, a comment, a processing instruction or a document type.</summary>
    public bool IsLeaf => Kind is ScriptNodeKind.Text or ScriptNodeKind.Comment or ScriptNodeKind.ProcessingInstruction or ScriptNodeKind.DocumentType;

    /// <summary>The parent node, or null for the document and for a node that is not in the tree.</summary>
    public ScriptNode? Parent => Box.ParentBox is { } parent ? OwnerDocument.Wrap(parent) : null;

    /// <summary>The node's children, in order. Text a node holds directly is a child like any other.</summary>
    public IReadOnlyList<ScriptNode> Children => [.. Box.Boxes.Where(IsPartOfSource).Select(OwnerDocument.Wrap)];

    /// <summary>The element children of the node, in order.</summary>
    public IReadOnlyList<ScriptNode> ChildElements => [.. Box.Boxes.Where(b => b.HtmlTag is not null && IsPartOfSource(b)).Select(OwnerDocument.Wrap)];

    /// <summary>The first child, or null.</summary>
    public ScriptNode? FirstChild => Children.FirstOrDefault();

    /// <summary>The last child, or null.</summary>
    public ScriptNode? LastChild => Children.LastOrDefault();

    /// <summary>The sibling before this node, or null.</summary>
    public ScriptNode? PreviousSibling => Sibling(-1);

    /// <summary>The sibling after this node, or null.</summary>
    public ScriptNode? NextSibling => Sibling(1);

    /// <summary>Whether the node is in the document's tree, or in a shadow tree whose host is (the DOM Standard's "connected": its shadow-including root is the document).</summary>
    public bool IsConnected
    {
        get
        {
            for (var box = Box; box is not null; box = box.ParentBox ?? box.OwnedShadowRoot?.Host)
            {
                if (ReferenceEquals(box, OwnerDocument.RootBox))
                    return true;
            }

            return false;
        }
    }

    /// <summary>The shadow tree attached to an element, whatever its mode, or null.</summary>
    public ScriptNode? ShadowRoot => Box.HtmlTag is not null && Box.ShadowRoot is { } shadow ? OwnerDocument.Wrap(shadow.Root) : null;

    /// <summary>How a shadow root was made, or null for a node that is not one.</summary>
    public ScriptShadowRootOptions? ShadowRootOptions => Box.OwnedShadowRoot is { } shadow
        ? new ScriptShadowRootOptions(shadow.Mode == ShadowRootMode.Closed, shadow.DelegatesFocus, shadow.Clonable, shadow.Serializable, shadow.ManualSlotAssignment)
        : null;

    /// <summary>The element a shadow root is attached to, or null for a node that is not a shadow root.</summary>
    public ScriptNode? Host => Box.OwnedShadowRoot is { } shadow ? OwnerDocument.Wrap(shadow.Host) : null;

    /// <summary>The root of the tree the node is in, which is the document, a shadow root or the topmost node of a tree that is not in the document; with <paramref name="composed"/> a shadow root gives its host's root.</summary>
    /// <param name="composed">whether to continue from a shadow root to its host</param>
    /// <returns>the root</returns>
    public ScriptNode GetRootNode(bool composed)
    {
        var box = Box;
        while (true)
        {
            while (box.ParentBox is { } parent)
                box = parent;

            if (composed && box.OwnedShadowRoot is { } shadow)
                box = shadow.Host;
            else
                return OwnerDocument.Wrap(box);
        }
    }

    /// <summary>Attaches a shadow tree to this element and gives its root (DOM Standard "attach a shadow root").</summary>
    /// <param name="options">how the shadow root is made</param>
    /// <returns>the shadow root</returns>
    /// <exception cref="NotSupportedException">the element cannot have a shadow root</exception>
    /// <exception cref="InvalidOperationException">the element has one</exception>
    public ScriptNode AttachShadow(ScriptShadowRootOptions options)
    {
        if (Kind != ScriptNodeKind.Element || !ShadowRootInfo.CanHost(Box))
            throw new NotSupportedException("This element cannot have a shadow root.");
        var mode = options.Closed ? ShadowRootMode.Closed : ShadowRootMode.Open;
        if (Box.ShadowRoot is { } existing)
        {
            // A declarative shadow root that no script has taken yet is given to the first attachShadow of the same mode, emptied.
            if (!existing.Declarative || existing.Mode != mode)
                throw new InvalidOperationException("The element already has a shadow root.");

            foreach (var child in existing.Root.Boxes.ToArray())
                child.ParentBox = null;

            existing.Declarative = false;
            existing.DelegatesFocus = options.DelegatesFocus;
            existing.Clonable = options.Clonable;
            existing.Serializable = options.Serializable;
            existing.ManualSlotAssignment = options.ManualSlotAssignment;
            OwnerDocument.NoteChanged();
            return OwnerDocument.Wrap(existing.Root);
        }

        var shadow = Box.AttachShadowRoot(mode);
        shadow.DelegatesFocus = options.DelegatesFocus;
        shadow.Clonable = options.Clonable;
        shadow.Serializable = options.Serializable;
        shadow.ManualSlotAssignment = options.ManualSlotAssignment;
        OwnerDocument.NoteChanged();
        return OwnerDocument.Wrap(shadow.Root);
    }

    /// <summary>The slot an element or text node a host has as a child is assigned to, or null (DOM Standard "assigned slot").</summary>
    public ScriptNode? AssignedSlot =>
        Box.ParentBox is { ShadowRoot: { } shadow } && Box.OwnedShadowRoot is null && ShadowTrees.SlotFor(shadow, Box) is { } slot ? OwnerDocument.Wrap(slot) : null;

    /// <summary>Assigns nodes to this slot (<c>slot.assign()</c>) when its shadow root has manual slot assignment; a node that is not a child of the host is ignored, and one given before goes to this slot instead.</summary>
    /// <param name="nodes">the nodes</param>
    public void AssignSlottables(IReadOnlyList<ScriptNode> nodes)
    {
        var root = Box;
        while (root.ParentBox is { } parent)
            root = parent;

        if (Box.HtmlTag is null || root.OwnedShadowRoot is not { ManualSlotAssignment: true } shadow)
            return;

        var given = new List<CssBox>();
        foreach (var node in nodes)
        {
            if (!ReferenceEquals(node.Box.ParentBox, shadow.Host) || (node.Box.HtmlTag is null && node.Box.Text is null))
                continue;

            foreach (var list in shadow.ManualAssignments.Values)
                list.Remove(node.Box);

            given.Add(node.Box);
        }

        shadow.ManualAssignments[Box] = given;
        OwnerDocument.NoteChanged();
        OwnerDocument.RaiseMutation(new ScriptMutation(ScriptMutationKind.Attributes, this, AttributeName: "slot-assignment"));
    }

    /// <summary>Gives the CSS text of the constructed style sheets adopted onto the document or a shadow root, which style it after its own style sheets.</summary>
    /// <param name="sheets">the text of each sheet, in order</param>
    public void SetAdoptedStyleSheets(IReadOnlyList<string> sheets)
    {
        if (Kind is not (ScriptNodeKind.Document or ScriptNodeKind.ShadowRoot))
            return;

        Box.AdoptedCss = sheets.Count == 0 ? null : [.. sheets];
        OwnerDocument.NoteChanged();
    }

    /// <summary>The nodes assigned to a slot (the nodes of its host that name it), in tree order; empty for a node that is not a slot of a shadow tree.</summary>
    public IReadOnlyList<ScriptNode> AssignedNodes
    {
        get
        {
            if (Box.HtmlTag is null)
                return [];

            var root = Box;
            while (root.ParentBox is { } parent)
                root = parent;

            if (root.OwnedShadowRoot is not { } shadow)
                return [];

            var assigned = shadow.Host.Boxes.Where(node => ReferenceEquals(ShadowTrees.SlotFor(shadow, node), Box)).ToList();
            if (shadow.ManualSlotAssignment && shadow.ManualAssignments.TryGetValue(Box, out var order))
                assigned = [.. order.Where(assigned.Contains)];

            return [.. assigned.Select(OwnerDocument.Wrap)];
        }
    }

    // A text box the parser kept for markup it dropped is empty: it is not a node of the document.
    private static bool IsPartOfSource(CssBox box) => box.HtmlTag is not null || box.Text is not null || SpecialNode.Of(box) is not null;

    private ScriptNode? Sibling(int step)
    {
        if (Box.ParentBox is not { } parent)
            return null;

        var siblings = parent.Boxes.Where(IsPartOfSource).ToList();
        var index = siblings.IndexOf(Box) + step;
        return index >= 0 && index < siblings.Count ? OwnerDocument.Wrap(siblings[index]) : null;
    }

    private void RequireElement()
    {
        if (Kind != ScriptNodeKind.Element)
            throw new InvalidOperationException("Only an element has attributes.");
    }

    /// <summary>The names of the element's attributes, in the order they were set.</summary>
    public IReadOnlyList<string> AttributeNames => Box.HtmlTag?.Attributes is { } attributes ? [.. attributes.Keys] : [];

    /// <summary>Whether the element is a popover that is showing, which <c>:popover-open</c> matches. A script host keeps it up to date.</summary>
    public bool IsPopoverOpen
    {
        get => Box.PopoverOpen;
        set => Box.PopoverOpen = value;
    }

    /// <summary>The value of an attribute, or null when the element has none by that name. The name is matched without regard to case.</summary>
    /// <param name="name">the attribute name</param>
    /// <returns>the value, or null</returns>
    public string? GetAttribute(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return Box.HtmlTag?.TryGetAttribute(name);
    }

    /// <summary>Whether the element has an attribute by that name.</summary>
    /// <param name="name">the attribute name</param>
    /// <returns>whether it has</returns>
    public bool HasAttribute(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return Box.HtmlTag?.HasAttribute(name) ?? false;
    }

    /// <summary>Sets an attribute of the element.</summary>
    /// <param name="name">the attribute name</param>
    /// <param name="value">the value</param>
    /// <exception cref="InvalidOperationException">the node is not an element</exception>
    public void SetAttribute(string name, string value)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(value);
        RequireElement();
        var before = Box.HtmlTag!.TryGetAttribute(name);
        Box.HtmlTag!.SetAttribute(name, value);
        OwnerDocument.NoteChanged();
        OwnerDocument.RaiseMutation(new ScriptMutation(ScriptMutationKind.Attributes, this, AttributeName: name, OldValue: before));
    }

    /// <summary>Removes an attribute of the element, if it has it.</summary>
    /// <param name="name">the attribute name</param>
    /// <returns>whether the element had it</returns>
    public bool RemoveAttribute(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        if (Box.HtmlTag is not { } tag || !tag.HasAttribute(name))
            return false;

        var before = tag.TryGetAttribute(name);
        tag.RemoveAttribute(name);
        OwnerDocument.NoteChanged();
        OwnerDocument.RaiseMutation(new ScriptMutation(ScriptMutationKind.Attributes, this, AttributeName: name, OldValue: before));
        return true;
    }

    /// <summary>The element's <c>id</c> attribute, or the empty string.</summary>
    public string Id => GetAttribute("id") ?? string.Empty;

    /// <summary>The element's classes, in order.</summary>
    public IReadOnlyList<string> ClassNames =>
        GetAttribute("class")?.Split([' ', '\t', '\r', '\n', '\f'], StringSplitOptions.RemoveEmptyEntries) ?? [];

    /// <summary>Appends <paramref name="child"/> to this node's children, moving it from where it is.</summary>
    /// <param name="child">the node to add</param>
    /// <returns>the node added</returns>
    /// <exception cref="InvalidOperationException">the child is this node or one of its ancestors, or this node cannot have children</exception>
    public ScriptNode AppendChild(ScriptNode child) => InsertBefore(child, null);

    /// <summary>Inserts <paramref name="child"/> before <paramref name="reference"/>, moving it from where it is.</summary>
    /// <param name="child">the node to insert</param>
    /// <param name="reference">the child to insert before, or null to append</param>
    /// <returns>the node inserted</returns>
    /// <exception cref="InvalidOperationException">the child is this node or one of its ancestors, the reference is not a child of this node, or this node cannot have children</exception>
    public ScriptNode InsertBefore(ScriptNode child, ScriptNode? reference)
    {
        ArgumentNullException.ThrowIfNull(child);
        if (IsLeaf)
            throw new InvalidOperationException("A node of this kind has no children.");
        if (child.Kind == ScriptNodeKind.Document)
            throw new InvalidOperationException("The document cannot be a child.");
        if (child.Kind == ScriptNodeKind.ShadowRoot)
            throw new InvalidOperationException("A shadow root cannot be a child.");
        if (child.Kind == ScriptNodeKind.Fragment && IsInside(child.Box))
            throw new InvalidOperationException("A node cannot be put inside itself.");
        if (reference is not null && !ReferenceEquals(reference.Box.ParentBox, Box))
            throw new InvalidOperationException("The reference node is not a child of this node.");

        // A host-including ancestor: a node cannot go inside a shadow tree of itself either.
        for (var ancestor = Box; ancestor is not null; ancestor = ancestor.ParentBox ?? ancestor.OwnedShadowRoot?.Host)
        {
            if (ReferenceEquals(ancestor, child.Box))
                throw new InvalidOperationException("A node cannot be put inside itself.");
        }

        if (ReferenceEquals(reference?.Box, child.Box))
            return child;

        if (!ReferenceEquals(child.OwnerDocument, OwnerDocument))
            OwnerDocument.Adopt(child);

        if (child.Kind == ScriptNodeKind.Fragment)
        {
            var added = child.Children;
            foreach (var moved in child.Box.Boxes.ToArray())
            {
                moved.ParentBox = Box;
                if (reference is not null)
                    moved.SetBeforeBox(reference.Box);
            }

            OwnerDocument.NoteChanged();
            if (added.Count > 0)
                OwnerDocument.RaiseMutation(new ScriptMutation(ScriptMutationKind.ChildList, this, Added: added, Previous: added[0].PreviousSibling, Next: added[^1].NextSibling));

            return child;
        }

        // A node that is somewhere else is taken out of there first, which is a change of its own.
        if (child.Box.ParentBox is not null)
            child.Parent!.RemoveChild(child);

        child.Box.ParentBox = Box;
        if (reference is not null)
            child.Box.SetBeforeBox(reference.Box);

        OwnerDocument.NoteChanged();
        OwnerDocument.RaiseMutation(new ScriptMutation(ScriptMutationKind.ChildList, this, Added: [child], Previous: child.PreviousSibling, Next: child.NextSibling));
        return child;
    }

    private bool IsInside(CssBox box)
    {
        for (var ancestor = Box; ancestor is not null; ancestor = ancestor.ParentBox)
        {
            if (ReferenceEquals(ancestor, box))
                return true;
        }

        return false;
    }

    /// <summary>Takes a child out of this node.</summary>
    /// <param name="child">the child</param>
    /// <returns>the child removed</returns>
    /// <exception cref="InvalidOperationException">the node is not a child of this node</exception>
    public ScriptNode RemoveChild(ScriptNode child)
    {
        ArgumentNullException.ThrowIfNull(child);
        if (!ReferenceEquals(child.Box.ParentBox, Box))
            throw new InvalidOperationException("The node is not a child of this node.");

        var previous = child.PreviousSibling;
        var next = child.NextSibling;
        child.Box.ParentBox = null;
        OwnerDocument.NoteChanged();
        OwnerDocument.RaiseMutation(new ScriptMutation(ScriptMutationKind.ChildList, this, Removed: [child], Previous: previous, Next: next));
        return child;
    }

    /// <summary>Puts <paramref name="child"/> where <paramref name="existing"/> is, and takes <paramref name="existing"/> out.</summary>
    /// <param name="child">the new node</param>
    /// <param name="existing">the child to replace</param>
    /// <returns>the child replaced</returns>
    /// <exception cref="InvalidOperationException">the node is not a child of this node</exception>
    public ScriptNode ReplaceChild(ScriptNode child, ScriptNode existing)
    {
        ArgumentNullException.ThrowIfNull(child);
        ArgumentNullException.ThrowIfNull(existing);
        if (ReferenceEquals(child, existing))
            return existing;

        if (!ReferenceEquals(existing.Box.ParentBox, Box))
            throw new InvalidOperationException("The node is not a child of this node.");

        // One change: the new node(s) in, the old one out.
        var previous = existing.PreviousSibling;
        var next = existing.NextSibling;
        if (ReferenceEquals(previous, child))
            previous = child.PreviousSibling;
        if (ReferenceEquals(next, child))
            next = child.NextSibling;

        var added = child.Kind == ScriptNodeKind.Fragment ? child.Children : [child];
        OwnerDocument.SuppressMutations++;
        try
        {
            InsertBefore(child, existing);
            RemoveChild(existing);
        }
        finally
        {
            OwnerDocument.SuppressMutations--;
        }

        OwnerDocument.RaiseMutation(new ScriptMutation(ScriptMutationKind.ChildList, this, Added: added, Removed: [existing], Previous: previous, Next: next));
        return existing;
    }

    /// <summary>Takes the node out of its parent, if it has one.</summary>
    public void Remove() => Parent?.RemoveChild(this);

    /// <summary>Makes a copy of the node that is not in the tree.</summary>
    /// <param name="deep">whether to copy the node's descendants too</param>
    /// <returns>the copy</returns>
    /// <exception cref="NotSupportedException">the node is a shadow root</exception>
    public ScriptNode CloneNode(bool deep)
    {
        if (Kind == ScriptNodeKind.ShadowRoot)
            throw new NotSupportedException("A shadow root cannot be cloned.");

        return OwnerDocument.Wrap(Clone(Box, deep));
    }

    /// <summary>The contents of a <c>template</c> element as a fragment (the element has no children of its own); null for any other node.</summary>
    public ScriptNode? TemplateContent
    {
        get
        {
            if (Kind != ScriptNodeKind.Element || Box.IsWithinForeignContent || !string.Equals(TagName, "template", StringComparison.OrdinalIgnoreCase))
                return null;

            Box.TemplateContent ??= new CssBox(null, null);
            return OwnerDocument.Wrap(Box.TemplateContent);
        }
    }

    private static CssBox Clone(CssBox source, bool deep)
    {
        CssBox copy;
        if (source.HtmlTag is { } tag)
        {
            var attributes = tag.Attributes is null ? null : new Dictionary<string, string>(tag.Attributes, StringComparer.OrdinalIgnoreCase);
            copy = CssBox.CreateBox(new HtmlTag(tag.Name, tag.IsSingle, attributes));
            copy.TakeForeignStatusOf(source);
            if (deep)
            {
                foreach (var child in source.Boxes.Where(IsPartOfSource))
                    Clone(child, true).ParentBox = copy;

                if (source.TemplateContent is { } templateContent)
                {
                    var contentCopy = Clone(templateContent, true);
                    copy.TemplateContent = contentCopy;
                }
            }

            // A clonable shadow root is cloned with its host (DOM Standard "clone a node"), whatever the depth.
            if (source.ShadowRoot is { Clonable: true } shadow)
            {
                var shadowCopy = copy.AttachShadowRoot(shadow.Mode);
                shadowCopy.DelegatesFocus = shadow.DelegatesFocus;
                shadowCopy.Clonable = true;
                shadowCopy.Serializable = shadow.Serializable;
                shadowCopy.ManualSlotAssignment = shadow.ManualSlotAssignment;
                foreach (var child in shadow.Root.Boxes.Where(IsPartOfSource))
                    Clone(child, true).ParentBox = shadowCopy.Root;
            }
        }
        else if (SpecialNode.Of(source) is { } special)
        {
            copy = SpecialNode.Create(new SpecialNode(special.Kind, special.Name, special.Data, special.PublicId, special.SystemId));
        }
        else
        {
            copy = new CssBox(null, null) { Text = source.Text };
            if (SpecialNode.IsCData(source))
                SpecialNode.MarkCData(copy);

            if (deep && source.Text is null)
            {
                foreach (var child in source.Boxes.Where(IsPartOfSource))
                    Clone(child, true).ParentBox = copy;
            }
        }

        return copy;
    }

    /// <summary>The text of the node and everything inside it. Setting it replaces the node's children with one text node (an element) or changes the text (a text node).</summary>
    public string TextContent
    {
        get
        {
            if (IsLeaf)
                return Data ?? string.Empty;

            var text = new System.Text.StringBuilder();
            Collect(Box, text);
            return text.ToString();
        }

        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (IsLeaf)
            {
                if (Kind != ScriptNodeKind.DocumentType)
                    Data = value;

                return;
            }

            var removed = Children;
            foreach (var child in Box.Boxes.ToArray())
                child.ParentBox = null;

            ScriptNode[] added = [];
            if (value.Length > 0)
                added = [OwnerDocument.Wrap(new CssBox(Box, null) { Text = value })];

            OwnerDocument.NoteChanged();
            if (removed.Count > 0 || added.Length > 0)
                OwnerDocument.RaiseMutation(new ScriptMutation(ScriptMutationKind.ChildList, this, Added: added, Removed: removed));
        }
    }

    private static void Collect(CssBox box, System.Text.StringBuilder text)
    {
        foreach (var child in box.Boxes)
        {
            if (child.HtmlTag is null && child.Text is { } own)
                text.Append(own);
            else if (child.HtmlTag is not null)
                Collect(child, text);
        }
    }

    /// <summary>The HTML of the node's children. Setting it parses the markup and replaces the children with what it makes.</summary>
    public string InnerHtml
    {
        get => ScriptSerializer.SerializeChildren(Box);
        set => SetInnerHtml(value, declarativeShadowRoots: false);
    }

    /// <summary>
    /// Replaces the children with what the markup makes, as <see cref="InnerHtml"/> does, except that a <c>template</c> with a <c>shadowrootmode</c> attribute makes
    /// a shadow root of its parent (what <c>setHTMLUnsafe</c> does; <see cref="InnerHtml"/> leaves such a template a template).
    /// </summary>
    /// <param name="markup">the markup</param>
    public void SetHtmlUnsafe(string markup) => SetInnerHtml(markup, declarativeShadowRoots: true);

    private void SetInnerHtml(string value, bool declarativeShadowRoots)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (IsLeaf)
            throw new InvalidOperationException("A node of this kind has no markup.");

        var removed = Children;
        var target = Box.TemplateContent ?? Box;
        foreach (var child in target.Boxes.ToArray())
            child.ParentBox = null;

        var holder = ParseInContext(value, declarativeShadowRoots);
        foreach (var child in holder.Boxes.ToArray())
            child.ParentBox = target;

        OwnerDocument.NoteChanged();
        var added = Children;
        if (removed.Count > 0 || added.Count > 0)
            OwnerDocument.RaiseMutation(new ScriptMutation(ScriptMutationKind.ChildList, this, Added: added, Removed: removed));
    }

    /// <summary>Whether this node is a <c>math</c> element or inside one: markup parsed for it is MathML, where an element may close itself (<c>&lt;mspace/&gt;</c>).</summary>
    internal bool InMathMl
    {
        get
        {
            for (var box = Box; box is not null; box = box.ParentBox)
            {
                if (box.HtmlTag is { } tag && tag.Name.Equals("math", StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }
    }

    /// <summary>Parses markup that goes into this node (as <see cref="InnerHtml"/> does) and holds the nodes in a holder that is not in the tree.</summary>
    /// <param name="markup">the markup</param>
    /// <param name="declarativeShadowRoots">whether a <c>template</c> with a <c>shadowrootmode</c> attribute makes a shadow root of its parent</param>
    /// <returns>the holder</returns>
    internal CssBox ParseFragmentInContext(string markup, bool declarativeShadowRoots = false) => ParseInContext(markup, declarativeShadowRoots);

    // The fragment parsing algorithm needs the element the markup goes into: a <td> is dropped outside a table, so a table part's own markup is parsed
    // inside the ancestors it needs and the parsed element's children are what is taken.
    private CssBox ParseInContext(string markup, bool declarativeShadowRoots = false)
    {
        var chain = InMathMl
            ? ((TagName?.ToLowerInvariant()) is "mi" or "mo" or "mn" or "ms" or "mtext" ? new[] { "math", TagName!.ToLowerInvariant() } : ["math"])
            : (TagName?.ToLowerInvariant()) switch
        {
            "tr" => new[] { "table", "tbody", "tr" },
            "tbody" or "thead" or "tfoot" => new[] { "table", TagName!.ToLowerInvariant() },
            "table" => new[] { "table" },
            "colgroup" => new[] { "table", "colgroup" },
            "select" => new[] { "select" },
            "optgroup" => new[] { "select", "optgroup" },
            "head" or "html" => [],
            _ => [],
        };

        if (chain.Length == 0)
            return MarkScriptsStarted(HtmlParser.ParseDocument(markup, out _, null, document: false, scripting: true, allowDeclarativeShadowRoots: declarativeShadowRoots));

        var wrapped = HtmlParser.ParseDocument(
            string.Concat(chain.Select(t => $"<{t}>")) + markup, out _, null, document: false, scripting: true, allowDeclarativeShadowRoots: declarativeShadowRoots);

        var holder = wrapped;
        foreach (var _ in chain)
            holder = holder.Boxes.FirstOrDefault(b => b.HtmlTag is not null) ?? holder;

        return MarkScriptsStarted(holder);
    }

    // The fragment parsing algorithm sets "already started" on the scripts it makes, so markup given to innerHTML never runs a script.
    private static CssBox MarkScriptsStarted(CssBox root)
    {
        foreach (var box in root.Boxes)
        {
            if (box.HtmlTag is { } tag && tag.Name.Equals("script", StringComparison.OrdinalIgnoreCase))
                box.ScriptStarted = true;
            MarkScriptsStarted(box);
        }

        return root;
    }

    /// <summary>Whether a <c>script</c> element has run or was made by the fragment parser, so that it does not run (again).</summary>
    public bool ScriptAlreadyStarted
    {
        get => Box.ScriptStarted;
        set => Box.ScriptStarted = value;
    }

    /// <summary>The HTML of the node itself and its children.</summary>
    public string OuterHtml => ScriptSerializer.SerializeNode(Box);

    /// <summary>
    /// The HTML of the node's children, with the shadow trees of its descendants written as declarative shadow roots (<c>&lt;template shadowrootmode&gt;</c>):
    /// those that are serializable when <paramref name="serializableShadowRoots"/> is set, and those <paramref name="shadowRoots"/> lists whatever they are.
    /// </summary>
    /// <param name="serializableShadowRoots">whether the shadow trees that say they are serializable are written</param>
    /// <param name="shadowRoots">shadow roots to write whether or not they are serializable</param>
    /// <returns>the markup</returns>
    public string GetHtml(bool serializableShadowRoots, IReadOnlyList<ScriptNode>? shadowRoots = null)
    {
        var explicitRoots = shadowRoots is { Count: > 0 } ? new HashSet<CssBox>(shadowRoots.Select(root => root.Box), ReferenceEqualityComparer.Instance as IEqualityComparer<CssBox>) : null;
        return ScriptSerializer.SerializeChildren(Box, new ShadowSerialization(serializableShadowRoots, explicitRoots));
    }

    /// <summary>The first element at or below this node that the CSS selector matches, or null.</summary>
    /// <param name="selector">a selector list</param>
    /// <returns>the element, or null</returns>
    /// <exception cref="ArgumentException">the selector is not valid</exception>
    public ScriptNode? QuerySelector(string selector) => QuerySelectorAll(selector, firstOnly: true).FirstOrDefault();

    /// <summary>The elements below this node that the CSS selector matches, in document order.</summary>
    /// <param name="selector">a selector list</param>
    /// <returns>the elements</returns>
    /// <exception cref="ArgumentException">the selector is not valid</exception>
    public IReadOnlyList<ScriptNode> QuerySelectorAll(string selector) => QuerySelectorAll(selector, firstOnly: false);

    private List<ScriptNode> QuerySelectorAll(string selector, bool firstOnly)
    {
        var parsed = Parse(selector);
        var found = new List<ScriptNode>();

        bool Walk(CssBox box)
        {
            foreach (var child in box.Boxes.ToArray())
            {
                if (child.HtmlTag is null)
                    continue;

                if (CssData.SelectorMatches(parsed, child))
                {
                    found.Add(OwnerDocument.Wrap(child));
                    if (firstOnly)
                        return true;
                }

                if (Walk(child))
                    return true;
            }

            return false;
        }

        Walk(Box);
        return found;
    }

    /// <summary>Whether the element matches the CSS selector.</summary>
    /// <param name="selector">a selector list</param>
    /// <returns>whether it matches</returns>
    /// <exception cref="ArgumentException">the selector is not valid</exception>
    public bool Matches(string selector) => Box.HtmlTag is not null && CssData.SelectorMatches(Parse(selector), Box);

    /// <summary>The closest element at or above this one that the CSS selector matches, or null.</summary>
    /// <param name="selector">a selector list</param>
    /// <returns>the element, or null</returns>
    /// <exception cref="ArgumentException">the selector is not valid</exception>
    public ScriptNode? Closest(string selector)
    {
        var parsed = Parse(selector);
        for (var box = Box; box is not null; box = box.ParentBox)
        {
            if (box.HtmlTag is not null && CssData.SelectorMatches(parsed, box))
                return OwnerDocument.Wrap(box);
        }

        return null;
    }

    private static ISelector Parse(string selector)
    {
        ArgumentNullException.ThrowIfNull(selector);
        return SelectorParser.ParseSelector(selector) ?? throw new ArgumentException($"'{selector}' is not a valid selector.", nameof(selector));
    }

    /// <inheritdoc />
    public override string ToString() => Kind switch
    {
        ScriptNodeKind.Element => $"<{TagName}>",
        ScriptNodeKind.Text => "#text",
        ScriptNodeKind.Comment => "#comment",
        ScriptNodeKind.ProcessingInstruction => "#processing-instruction",
        ScriptNodeKind.DocumentType => "#doctype",
        ScriptNodeKind.Fragment => "#fragment",
        _ => "#document",
    };
}
