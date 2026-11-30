using PeachBrackets.Dom;
using System;
using System.Collections.Generic;
using System.Linq;

namespace PeachBrackets.Scripting.Internal;

/// <summary>
/// What a script may ask of any node, whatever its kind: a script reaches <c>getAttribute</c>, <c>data</c> and the like through a prototype that is shared by every node kind,
/// so the binding asks a node typed as <see cref="PeachBrackets.Dom.Node"/> and gets the answer of the kind it is (nothing, for a kind that has none). Every one of them is
/// the public DOM member of the kind it names; nothing here is DOM behavior.
/// </summary>
internal static class NodeAccess
{
    extension(DomNode node)
    {
        /// <summary>The element's name as the document spells it, or null for a node that is not an element.</summary>
        public string? LocalName => (node as DomElement)?.LocalName;

        /// <summary>The namespace of an element in foreign content (MathML or SVG), or null.</summary>
        public string? ForeignNamespace => node is DomElement { IsHtmlElement: false } foreign ? foreign.NamespaceURI : null;

        /// <summary>The text of a text, comment or processing instruction node, or null for another node; setting it changes the text.</summary>
        public string? Data
        {
            get => (node as DomCharacterData)?.Data;
            set
            {
                ArgumentNullException.ThrowIfNull(value);
                if (node is not DomCharacterData data)
                    throw new InvalidOperationException("Only a text, comment or processing instruction node has data.");

                data.Data = value;
            }
        }

        /// <summary>The name of a document type, or the target of a processing instruction; null for any other node.</summary>
        public string? Name => node switch { DomDocumentType type => type.Name, DomProcessingInstruction instruction => instruction.Target, _ => null };

        /// <summary>Whether the node is a CDATA section.</summary>
        public bool IsCDataSection => node is CDataSection;

        /// <summary>Whether the node cannot have children: text, a comment, a processing instruction or a document type.</summary>
        public bool IsLeaf => node is DomCharacterData or DomDocumentType;

        /// <summary>The element children of a node, in order.</summary>
        public IReadOnlyList<DomElement> ChildElementList() => [.. node.ChildNodes.OfType<DomElement>()];

        /// <summary>The names of the element's attributes, in order; none for another node.</summary>
        public IReadOnlyList<string> AttributeNames => node is DomElement element ? element.GetAttributeNames() : [];

        /// <summary>The value of an attribute, or null when the node has none by that name.</summary>
        public string? GetAttribute(string name) => (node as DomElement)?.GetAttribute(name);

        /// <summary>Whether the node is an element with an attribute by that name.</summary>
        public bool HasAttribute(string name) => (node as DomElement)?.HasAttribute(name) ?? false;

        /// <summary>Sets an attribute of an element.</summary>
        /// <exception cref="InvalidOperationException">the node is not an element</exception>
        public void SetAttribute(string name, string value) => (node as DomElement ?? throw new InvalidOperationException("Only an element has attributes.")).SetAttribute(name, value);

        /// <summary>Removes an attribute of an element, if it has it.</summary>
        public void RemoveAttribute(string name) => (node as DomElement)?.RemoveAttribute(name);

        /// <summary>The first element at or below the node that the selector matches, or null.</summary>
        public DomElement? QuerySelector(string selector) => node switch
        {
            DomElement element => element.QuerySelector(selector),
            DomDocument document => document.QuerySelector(selector),
            DomFragment fragment => fragment.QuerySelector(selector),
            _ => null,
        };

        /// <summary>The elements below the node that the selector matches, in document order.</summary>
        public IReadOnlyList<DomElement> QuerySelectorAll(string selector) => node switch
        {
            DomElement element => element.QuerySelectorAll(selector),
            DomDocument document => document.QuerySelectorAll(selector),
            DomFragment fragment => fragment.QuerySelectorAll(selector),
            _ => [],
        };
    }
}
