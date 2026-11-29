using PeachBrackets.Dom;
using PeachBrackets.Html.Dom;
using PeachBrackets.ScriptHosting;
using System;
using System.Collections.Generic;
using System.Linq;
using DomShadowRootMode = PeachBrackets.Dom.ShadowRootMode;
using DomText = PeachBrackets.Dom.Text;
using HtmlShadowRootMode = PeachBrackets.Html.Dom.ShadowRootMode;

namespace PeachBrackets.Html.Parse
{
    /// <summary>
    /// Makes the DOM of a document from the box tree the HTML parser builds. The parser writes boxes (an element is a box with an <see cref="HtmlTag"/>, text
    /// is a box with <c>Text</c>, a declarative shadow root hangs off its host); this reads that tree as the DOM it stands for, so the rest of the engine can
    /// work from nodes. It is the reference a parser that builds the DOM itself is tested against.
    /// </summary>
    internal static class DomFromBoxes
    {
        /// <summary>Builds a document from the children of <paramref name="root"/>.</summary>
        /// <param name="root">the root box the parser filled</param>
        /// <param name="mode">the mode the parse reported</param>
        /// <param name="doctype">the name and identifiers of the DOCTYPE, or null when the source had none</param>
        /// <returns>the document</returns>
        public static Document Build(CssBox root, DocumentMode mode, (string Name, string PublicId, string SystemId)? doctype = null)
        {
            var document = new Document { Mode = mode };
            if (doctype is { } type)
            {
                document.AppendChild(document.CreateDocumentType(type.Name, type.PublicId, type.SystemId));
            }

            AppendChildren(document, document, root, parentNamespace: Namespaces.Html);
            return document;
        }

        /// <summary>Builds a fragment of the document whose nodes are the children of <paramref name="root"/>.</summary>
        /// <param name="document">the document the nodes belong to</param>
        /// <param name="root">the root box the parser filled</param>
        /// <returns>the fragment</returns>
        public static DocumentFragment BuildFragment(Document document, CssBox root)
        {
            var fragment = document.CreateDocumentFragment();
            AppendChildren(document, fragment, root, parentNamespace: Namespaces.Html);
            return fragment;
        }

        private static void AppendChildren(Document document, Node parent, CssBox box, string parentNamespace)
        {
            foreach (var child in box.Boxes)
            {
                if (child.HtmlTag is { } tag)
                {
                    parent.AppendChild(ElementOf(document, child, tag, parentNamespace));
                }
                else if (SpecialNode.Of(child) is { } special)
                {
                    switch (special.Kind)
                    {
                        case ScriptNodeKind.Comment:
                            parent.AppendChild(document.CreateComment(special.Data));
                            break;
                        case ScriptNodeKind.ProcessingInstruction:
                            parent.AppendChild(document.CreateProcessingInstruction(special.Name, special.Data));
                            break;
                        case ScriptNodeKind.DocumentType:
                            parent.AppendChild(document.CreateDocumentType(special.Name, special.PublicId, special.SystemId));
                            break;
                    }
                }
                else if (child.Text is { } text)
                {
                    AppendText(document, parent, text);
                }
            }
        }

        private static Element ElementOf(Document document, CssBox box, HtmlTag tag, string parentNamespace)
        {
            var ns = !box.IsWithinForeignContent ? Namespaces.Html
                : box is CssBoxSvg ? Namespaces.Svg
                : box is CssBoxMath ? Namespaces.MathMl
                : parentNamespace;
            var element = document.CreateParsedElement(ns, tag.Name);
            if (tag.Attributes is { } attributes)
            {
                foreach (var (name, value) in attributes)
                {
                    var (attributeNamespace, prefix, local) = box.IsWithinForeignContent ? AdjustForeignAttribute(name) : (null, null, name);
                    element.AddAttribute(attributeNamespace, prefix, local, value);
                }
            }

            // The content of a template is not its children: the parser's tree holds it as children, and the DOM keeps it in the template's own fragment.
            var holder = element.Content ?? (Node)element;
            if (box.ForeignText is { Length: > 0 } foreignText)
            {
                AppendText(document, holder, foreignText);
            }

            AppendChildren(document, holder, box, ns);

            if (box.ShadowRoot is { } info)
            {
                var shadow = element.AttachShadow(new ShadowRootInit(info.Mode == HtmlShadowRootMode.Open ? DomShadowRootMode.Open : DomShadowRootMode.Closed)
                {
                    DelegatesFocus = info.DelegatesFocus,
                    Clonable = info.Clonable,
                    Serializable = info.Serializable,
                    SlotAssignment = info.ManualSlotAssignment ? SlotAssignmentMode.Manual : SlotAssignmentMode.Named,
                });
                AppendChildren(document, shadow, info.Root, Namespaces.Html);
            }

            return element;
        }

        // Adjacent text is one text node, as the parser's "insert a character" does.
        private static void AppendText(Document document, Node parent, string text)
        {
            if (parent.LastChild is DomText { NodeType: NodeType.Text } last)
            {
                last.AppendData(text);
            }
            else
            {
                parent.AppendChild(document.CreateTextNode(text));
            }
        }

        // The standard's "adjust foreign attributes": a few prefixed names of SVG and MathML elements are in a namespace of their own.
        internal static (string? Namespace, string? Prefix, string Local) AdjustForeignAttribute(string name)
        {
            if (name.StartsWith("xlink:", StringComparison.OrdinalIgnoreCase) && name.Length > 6)
            {
                return (Namespaces.XLink, "xlink", name[6..]);
            }

            if (name.StartsWith("xml:", StringComparison.OrdinalIgnoreCase) && name.Length > 4)
            {
                return (Namespaces.Xml, "xml", name[4..]);
            }

            if (name.Equals("xmlns", StringComparison.OrdinalIgnoreCase))
            {
                return (Namespaces.Xmlns, null, "xmlns");
            }

            if (name.StartsWith("xmlns:", StringComparison.OrdinalIgnoreCase) && name.Length > 6)
            {
                return (Namespaces.Xmlns, "xmlns", name[6..]);
            }

            return (null, null, name);
        }
    }
}
