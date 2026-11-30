using System;
using System.Collections.Generic;
using System.Linq;

namespace PeachBrackets.Dom;

/// <summary>The kind of a <see cref="Node"/>, with the values the standard's <c>nodeType</c> has.</summary>
public enum NodeType
{
    /// <summary>An <see cref="Element"/>.</summary>
    Element = 1,

    /// <summary>An <see cref="Attr"/>.</summary>
    Attribute = 2,

    /// <summary>A <see cref="Text"/> node.</summary>
    Text = 3,

    /// <summary>A <see cref="CDataSection"/>.</summary>
    CDataSection = 4,

    /// <summary>A <see cref="ProcessingInstruction"/>.</summary>
    ProcessingInstruction = 7,

    /// <summary>A <see cref="Comment"/>.</summary>
    Comment = 8,

    /// <summary>A <see cref="Document"/>.</summary>
    Document = 9,

    /// <summary>A <see cref="DocumentType"/>.</summary>
    DocumentType = 10,

    /// <summary>A <see cref="DocumentFragment"/> (a <see cref="ShadowRoot"/> is one).</summary>
    DocumentFragment = 11,
}
