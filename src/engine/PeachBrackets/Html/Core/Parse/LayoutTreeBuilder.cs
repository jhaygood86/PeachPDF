using PeachBrackets.Dom;
using PeachBrackets.Html.Dom;
using PeachBrackets.Html.Utils;
using PeachBrackets.MathML;
using System;
using System.Collections.Generic;
using System.Linq;
using DomShadowRootMode = PeachBrackets.Dom.ShadowRootMode;
using DomText = PeachBrackets.Dom.Text;
using HtmlShadowRootMode = PeachBrackets.Html.Dom.ShadowRootMode;

namespace PeachBrackets.Html.Parse
{
    /// <summary>What a layout tree is made from a document for.</summary>
    internal sealed class LayoutTreeOptions
    {
        /// <summary>Whether a MathML token's text stays a child text box (a script reads the tree) and is not held on the element.</summary>
        public bool KeepTokenText { get; init; }

        /// <summary>
        /// Whether an inline <c>&lt;math&gt;</c> whose markup is plain MathML becomes source elements held by its box (the compact form layout reads, which nothing
        /// else needs to see) instead of boxes; a script that reads the tree wants boxes.
        /// </summary>
        public bool MathAsSource { get; init; }

        /// <summary>Whether a canvas whose children are drawable is a box that holds them (see <see cref="CssBox.CanvasSubtreesWanted"/>).</summary>
        public bool CanvasSubtrees { get; init; }

        /// <summary>The size a canvas that stands in for an OffscreenCanvas is laid out at, whatever its attributes say; null for none.</summary>
        public Func<Element, (double Width, double Height)?>? PlaceholderSizeOf { get; init; }

        /// <summary>
        /// Whether the document is the one a script host changed: what the DOM holds of a template is not laid out (the template is not displayed), and the constructed
        /// style sheets and manual slot assignments a script made come along.
        /// </summary>
        public bool Scripted { get; init; }

        /// <summary>
        /// Whether the document is XHTML read as XML (see <see cref="XhtmlDomParser"/>): an element in a namespace other than HTML, SVG and MathML is named by its
        /// qualified name, one that is not in the HTML namespace never gets the box class its name asks for (a foreign <c>img</c> is not an image), and the language
        /// <c>xml:lang</c> gives is the element's <c>lang</c> when it has none.
        /// </summary>
        public bool Xml { get; init; }
    }

    /// <summary>
    /// Makes the layout tree of a document from its DOM: a box for each element (of the subclass its tag asks for) and each run of text, the way the
    /// parser that builds boxes made them, and the shadow roots and template content of the DOM as the box tree holds them. The style cascade and
    /// the structural corrections then reshape this tree for layout; the DOM it was made from is left as it was, and each element and the box made
    /// for it point at each other.
    /// </summary>
    internal static class LayoutTreeBuilder
    {
        /// <summary>The document mode the DOM's document type gives, as a parser reading it as markup would work it out.</summary>
        public static DocumentMode ModeOf(Document document)
        {
            foreach (var child in document.ChildNodes)
            {
                if (child is DocumentType type)
                {
                    return HtmlParser.ModeOfDocumentType(
                        type.Name,
                        type.PublicId.Length > 0 ? type.PublicId : null,
                        type.SystemId.Length > 0 ? type.SystemId : null);
                }

                if (child is Element || (child is DomText text && !HtmlUtils.IsNullOrCollapsibleWhitespace(text.Data)))
                    break;
            }

            return DocumentMode.Quirks;
        }

        /// <summary>Builds the box tree of a document for the load of a page that has no script host.</summary>
        /// <param name="document">the document</param>
        /// <param name="keepTokenText">whether a MathML token's text stays a child text box and is not held on the element</param>
        /// <param name="mathAsSource">whether inline MathML becomes source elements</param>
        /// <returns>the root box</returns>
        public static CssBox Build(Document document, bool keepTokenText, bool mathAsSource = false) =>
            Build(document, new LayoutTreeOptions { KeepTokenText = keepTokenText, MathAsSource = mathAsSource });

        /// <summary>Builds the box tree of a document: a block root over the boxes of the document's children.</summary>
        /// <param name="document">the document</param>
        /// <param name="options">what the tree is for</param>
        /// <returns>the root box</returns>
        public static CssBox Build(Document document, LayoutTreeOptions options)
        {
            // The boxes are made here, before they belong to a container, so what they need of it is said as the parser says it.
            CssBox.CanvasSubtreesWanted = options.CanvasSubtrees;
            try
            {
                var root = CssBox.CreateBlock();
                if (options.Scripted && document.AdoptedStyleSheetTexts is { } adopted)
                    root.AdoptedCss = [.. adopted];

                new Builder(options).AppendChildren(document, root);
                return root;
            }
            finally
            {
                CssBox.CanvasSubtreesWanted = false;
            }
        }

        /// <summary>
        /// Makes the boxes of the shadow tree an element was given after its own box was made, and attaches them to <paramref name="hostBox"/>, which keeps the boxes it has: the
        /// light children, which the flattening puts in the slots they are assigned to. A declarative page's HTML fragment is a host made this way.
        /// </summary>
        /// <param name="host">the host element</param>
        /// <param name="hostBox">its box, whose children are the boxes made of its light children (by <see cref="Element.PrimaryBox"/>)</param>
        /// <param name="options">what the tree is for</param>
        public static void BuildShadow(Element host, CssBox hostBox, LayoutTreeOptions options)
        {
            CssBox.CanvasSubtreesWanted = options.CanvasSubtrees;
            try
            {
                var builder = new Builder(options);
                foreach (var child in host.ChildNodes)
                {
                    if (child is Element { PrimaryBox: { } lightBox })
                        builder.NoteBox(child, lightBox);
                }

                builder.AttachShadow(host, hostBox);
            }
            finally
            {
                CssBox.CanvasSubtreesWanted = false;
            }
        }

        /// <summary>Makes the boxes of an element's children and puts them in <paramref name="box"/>, the box that was made of the element.</summary>
        /// <param name="element">the element, as the DOM has it now</param>
        /// <param name="box">its box, which holds no child</param>
        /// <param name="options">what the tree is for</param>
        public static void BuildContents(Element element, CssBox box, LayoutTreeOptions options)
        {
            CssBox.CanvasSubtreesWanted = options.CanvasSubtrees;
            try
            {
                new Builder(options).AppendChildren(element.Content ?? (Node)element, box);
            }
            finally
            {
                CssBox.CanvasSubtreesWanted = false;
            }
        }

        /// <summary>
        /// <see cref="BuildContents"/> for the children of the element from the <paramref name="fromChild"/>-th to before the <paramref name="toChild"/>-th: the boxes of what was added.
        /// </summary>
        /// <param name="element">the element in the DOM</param>
        /// <param name="box">its box, which holds the boxes of the children before <paramref name="fromChild"/></param>
        /// <param name="fromChild">the index in its child nodes of the first to make a box of</param>
        /// <param name="toChild">the index one past the last</param>
        /// <param name="options">what the tree is for</param>
        public static void BuildContentsFrom(Element element, CssBox box, int fromChild, int toChild, LayoutTreeOptions options)
        {
            CssBox.CanvasSubtreesWanted = options.CanvasSubtrees;
            try
            {
                new Builder(options).AppendChildren(element.Content ?? (Node)element, box, fromChild, toChild);
            }
            finally
            {
                CssBox.CanvasSubtreesWanted = false;
            }
        }

        private sealed class Builder(LayoutTreeOptions options)
        {
            // The boxes made for the nodes a manual slot assignment names. Only a script makes one, so until some node has been given a slot by hand there is no map
            // (a box for every node of the page, in a dictionary that grows as the tree does, is not free).
            private Dictionary<Node, CssBox>? _boxOf;

            private void Remember(Node node, CssBox box)
            {
                if (ShadowRoot.AnyManualAssignment)
                    (_boxOf ??= new(ReferenceEqualityComparer.Instance))[node] = box;
            }

            public void NoteBox(Node node, CssBox box) => Remember(node, box);

            public void AppendChildren(Node source, CssBox parent, int from = 0, int to = -1)
            {
                PeachBrackets.Utilities.StackGuard.Ensure();

                CssBox? previousText = null;
                var children = source.ChildNodes;
                var end = to < 0 ? children.Count : Math.Min(to, children.Count);
                for (var index = from; index < end; index++)
                {
                    var child = children[index];
                    switch (child)
                    {
                        case Element element:
                            Build(element, parent);
                            previousText = null;
                            break;
                        case DomText { NodeType: NodeType.Text } text when text.Data.Length > 0:
                            // Adjacent runs of text are one box.
                            if (previousText is not null)
                            {
                                previousText.Text += text.Data;
                                if (previousText.TextOrigin is { } textOrigin) textOrigin.Count++;
                                Remember(text, previousText);
                            }
                            else if (!options.KeepTokenText && parent.TryAbsorbForeignText(text.Data))
                            {
                                // A MathML token's text stays on its element (see CssBox.ForeignText).
                            }
                            else
                            {
                                previousText = CssBox.CreateBox(parent);
                                previousText.Text = text.Data;
                                previousText.TextOrigin = new TextOrigin(text);
                                Remember(text, previousText);
                            }

                            break;
                        default:
                            // A comment between two runs of text keeps them two boxes, as the parser that dropped it did.
                            previousText = null;
                            break;
                    }
                }
            }

            private void Build(Element element, CssBox parent)
            {
                var own = element.AttributeList;
                var attributes = own.Count == 0 ? null : new Dictionary<string, string>(own.Count, StringComparer.OrdinalIgnoreCase);
                for (var i = 0; i < own.Count; i++)
                    attributes!.TryAdd(own[i].Name, own[i].Value);

                // The language an XHTML document says with xml:lang as well as, or instead of, lang.
                if (options.Xml && attributes is not null && attributes.TryGetValue("xml:lang", out var xmlLang))
                    attributes.TryAdd("lang", xmlLang);

                // A canvas that stands in for an OffscreenCanvas is laid out at the size of its bitmap, whatever its attributes say.
                if (options.PlaceholderSizeOf is { } sizeOf && element is { IsHtmlElement: true, LocalName: "canvas" } && attributes is not null && sizeOf(element) is { } size)
                {
                    attributes["width"] = size.Width.ToString("0", System.Globalization.CultureInfo.InvariantCulture);
                    attributes["height"] = size.Height.ToString("0", System.Globalization.CultureInfo.InvariantCulture);
                }

                // The box class a name asks for is for the elements of HTML (and the <svg> and <math> that start foreign content); a name that only looks like <img> in another namespace is a plain box, in either syntax.
                var tag = new HtmlTag(XmlNameOf(element), attributes) { Node = element };
                var box = IsBoxFactoryName(element) ? CssBox.CreateBox(tag, parent) : new CssBox(parent, tag);

                element.PrimaryBox = box;
                Remember(element, box);

                if (options.MathAsSource && box is CssBoxMath math && !IsInsideMath(element) && CanBeSource(element))
                {
                    Fill(math.BeginSource(), element);
                    return;
                }

                // What the DOM holds in a template's content is what the parser leaves as the template's children; a script's template is not laid out.
                if (!(options.Scripted && element.Content is not null))
                    AppendChildren(element.Content ?? (Node)element, box);

                AttachShadow(element, box);
            }

            // The shadow tree of a host: its boxes go to a root of their own, kept apart from the host's until the tree is flattened.
            public void AttachShadow(Element element, CssBox box)
            {
                if (element.AttachedShadowRoot is { } shadow)
                {
                    var info = box.AttachShadowRoot(shadow.Mode == DomShadowRootMode.Open ? HtmlShadowRootMode.Open : HtmlShadowRootMode.Closed);
                    info.Declarative = true;
                    info.DomRoot = shadow;
                    shadow.LayoutScope = info;
                    info.DelegatesFocus = shadow.DelegatesFocus;
                    info.Clonable = shadow.Clonable;
                    info.Serializable = shadow.Serializable;
                    info.ManualSlotAssignment = shadow.SlotAssignment == SlotAssignmentMode.Manual;
                    if (options.Scripted && shadow.AdoptedStyleSheetTexts is { } adopted)
                        info.Root.AdoptedCss = [.. adopted];

                    AppendChildren(shadow, info.Root);
                    CopyManualAssignments(shadow, info);
                }
            }

            // Which box of the host's children a slot was given: the box made for each node.
            private void CopyManualAssignments(ShadowRoot shadow, ShadowRootInfo info)
            {
                if (shadow.SlotAssignment != SlotAssignmentMode.Manual || shadow.ManualAssignments.Count == 0)
                    return;

                foreach (var (slot, nodes) in shadow.ManualAssignments)
                {
                    if (_boxOf is null || !_boxOf.TryGetValue(slot, out var slotBox))
                        continue;

                    var boxes = new List<CssBox>();
                    foreach (var node in nodes)
                    {
                        if (_boxOf!.TryGetValue(node, out var box))
                            boxes.Add(box);
                    }

                    info.ManualAssignments[slotBox] = boxes;
                }
            }
        }

        // The tag name a box of an XHTML document carries: the local name for HTML, SVG and MathML, the qualified name for anything else.
        private static string XmlNameOf(Element element) =>
            element.NamespaceURI is Namespaces.Html or Namespaces.Svg or Namespaces.MathMl or null ? element.LocalName : element.QualifiedName;

        private static bool IsBoxFactoryName(Element element) =>
            element.NamespaceURI == Namespaces.Html
            || (element.NamespaceURI == Namespaces.Svg && element.LocalName == HtmlConstants.Svg)
            || (element.NamespaceURI == Namespaces.MathMl && element.LocalName == HtmlConstants.Math);

        private static bool IsInsideMath(Element element)
        {
            for (var ancestor = element.ParentNode; ancestor is not null; ancestor = ancestor.ParentNode)
            {
                if (ancestor is Element { LocalName: "math", NamespaceURI: Namespaces.MathMl }) return true;
            }

            return false;
        }

        // Whether the markup under a math element is what the source tree takes: MathML elements only, the HTML a token may hold being the part that is not.
        private static bool CanBeSource(Element math)
        {
            foreach (var child in math.ChildNodes)
            {
                if (child is Element element && !CanBeSourceElement(element)) return false;
            }

            return math.AttachedShadowRoot is null;
        }

        private static bool CanBeSourceElement(Element element)
        {
            if (element.NamespaceURI != Namespaces.MathMl || !HtmlParser.MathElementNames.Contains(element.LocalName) || element.AttachedShadowRoot is not null) return false;

            // A token holds HTML apart from mglyph and malignmark, and the source tree does not.
            var token = MathSourceElement.IsTokenName(element.LocalName);
            foreach (var child in element.ChildNodes)
            {
                if (child is not Element inner) continue;
                if (token && inner.LocalName is not ("mglyph" or "malignmark")) return false;
                if (!CanBeSourceElement(inner)) return false;
            }

            return true;
        }

        private static void Fill(MathSourceElement current, Element source)
        {
            foreach (var child in source.ChildNodes)
            {
                if (child is Element element)
                {
                    var attributes = element.Attributes.Count == 0 ? null : new Dictionary<string, string>(element.Attributes.Count, StringComparer.OrdinalIgnoreCase);
                    foreach (var attribute in element.Attributes)
                        attributes!.TryAdd(attribute.Name, attribute.Value);

                    Fill(current.AddElement(new HtmlTag(element.LocalName, attributes) { Node = element }), element);
                }
                else if (child is DomText { NodeType: NodeType.Text } text)
                {
                    current.AddText(text.Data);
                }
            }
        }
    }
}
