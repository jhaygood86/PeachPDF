using PeachBrackets.Dom;
using System.Linq;
using DomText = PeachBrackets.Dom.Text;

namespace PeachBrackets.Html.Parse;

/// <summary>
/// A copy of a document's trees for a second layout of the same page (the twin of a disclosure): what the markup was parsed into, with the shadow roots a script or
/// the parser attached whether or not they are clonable, which <see cref="Node.CloneNode"/> would leave out. Nothing the live document keeps for itself comes
/// along (form state, selections, the boxes): the copy is what a fresh parse of the same source makes.
/// </summary>
internal static class DocumentCopy
{
    /// <summary>Makes the copy.</summary>
    /// <param name="source">the document to copy</param>
    /// <returns>a document of its own with the same nodes</returns>
    public static Document Of(Document source)
    {
        var copy = new Document(source.IsHtml) { ContentType = source.ContentType, Mode = source.Mode };
        CopyChildren(source, copy, copy);
        return copy;
    }

    private static void CopyChildren(Node from, Node to, Document owner)
    {
        foreach (var child in from.ChildNodes)
        {
            if (CopyNode(child, owner) is { } made)
                to.AppendChildQuietly(made);
        }
    }

    private static Node? CopyNode(Node node, Document owner)
    {
        switch (node)
        {
            case Element element:
                return CopyElement(element, owner);
            case CDataSection cdata:
                return new CDataSection(owner, cdata.Data);
            case DomText text:
                return new DomText(owner, text.Data);
            case Comment comment:
                return new Comment(owner, comment.Data);
            case ProcessingInstruction instruction:
                return new ProcessingInstruction(owner, instruction.Target, instruction.Data);
            case DocumentType type:
                return new DocumentType(owner, type.Name, type.PublicId, type.SystemId);
            default:
                return null;
        }
    }

    private static Element CopyElement(Element element, Document owner)
    {
        var copy = new Element(owner, element.NamespaceURI, element.Prefix, element.LocalName) { ScriptAlreadyStarted = element.ScriptAlreadyStarted };
        foreach (var attribute in element.Attributes)
            copy.AddAttributeQuietly(attribute.NamespaceURI, attribute.Prefix, attribute.LocalName, attribute.Value);

        if (element.Content is { } content)
        {
            var fragment = new DocumentFragment(content.OwnerDocument ?? owner);
            CopyChildren(content, fragment, content.OwnerDocument ?? owner);
            copy.Content = fragment;
        }

        if (element.AttachedShadowRoot is { } shadow)
        {
            var root = copy.AttachShadow(new ShadowRootInit(shadow.Mode)
            {
                DelegatesFocus = shadow.DelegatesFocus,
                Clonable = shadow.Clonable,
                Serializable = shadow.Serializable,
                SlotAssignment = shadow.SlotAssignment,
            });
            root.Declarative = shadow.Declarative;
            CopyChildren(shadow, root, owner);
        }

        CopyChildren(element, copy, owner);
        return copy;
    }
}
