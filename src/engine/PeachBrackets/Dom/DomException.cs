using System;
using System.Collections.Generic;
using System.Linq;

namespace PeachBrackets.Dom;

/// <summary>
/// An operation on the DOM that the DOM standard says fails: <see cref="Node.AppendChild"/> of a node that cannot go there, an invalid name, an
/// attribute that does not exist. <see cref="Name"/> is the standard's <see href="https://developer.mozilla.org/docs/Web/API/DOMException">DOMException name</see>.
/// </summary>
public sealed class DomException : InvalidOperationException
{
    /// <summary>The node is not allowed where the operation would put it (a document inside an element, an ancestor inside its descendant).</summary>
    public const string HierarchyRequestError = nameof(HierarchyRequestError);

    /// <summary>The node the operation names is not a child of the node it was asked of.</summary>
    public const string NotFoundError = nameof(NotFoundError);

    /// <summary>A name is not a valid XML name.</summary>
    public const string InvalidCharacterError = nameof(InvalidCharacterError);

    /// <summary>The object is in a state in which the operation is not allowed.</summary>
    public const string InvalidStateError = nameof(InvalidStateError);

    /// <summary>The operation is not supported for this kind of node.</summary>
    public const string NotSupportedError = nameof(NotSupportedError);

    /// <summary>A qualified name, prefix and namespace do not agree with each other.</summary>
    public const string NamespaceError = nameof(NamespaceError);

    /// <summary>A string (a selector, a name, markup) does not follow the grammar it must.</summary>
    public const string SyntaxError = nameof(SyntaxError);

    /// <summary>The object cannot be modified (the outer markup of the child of a document).</summary>
    public const string NoModificationAllowedError = nameof(NoModificationAllowedError);

    /// <summary>An offset is past the end of the node it is an offset into.</summary>
    public const string IndexSizeError = nameof(IndexSizeError);

    /// <summary>The node is of a kind the operation cannot take (a document type as a boundary of a range).</summary>
    public const string InvalidNodeTypeError = nameof(InvalidNodeTypeError);

    /// <summary>The nodes are in different trees.</summary>
    public const string WrongDocumentError = nameof(WrongDocumentError);

    /// <summary>An attribute is already on another element.</summary>
    public const string InUseAttributeError = nameof(InUseAttributeError);

    /// <summary>The operation is not allowed on this object.</summary>
    public const string NotAllowedError = nameof(NotAllowedError);

    /// <summary>Makes an exception.</summary>
    /// <param name="name">the standard's name of the error, one of the constants of this type</param>
    /// <param name="message">what went wrong</param>
    public DomException(string name, string message) : base(message) => Name = name;

    /// <summary>The standard's name of the error, such as <see cref="HierarchyRequestError"/>.</summary>
    public string Name { get; }
}
