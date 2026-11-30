using System;
using System.Collections.Generic;
using System.Linq;

namespace PeachBrackets.Dom;

/// <summary>
/// A node that holds text and has no children: <see cref="Text"/>, <see cref="CDataSection"/>, <see cref="Comment"/> and
/// <see cref="ProcessingInstruction"/> (the standard's <see href="https://developer.mozilla.org/docs/Web/API/CharacterData">CharacterData</see>).
/// </summary>
public abstract partial class CharacterData : Node
{
    private string _data;

    internal CharacterData(Document? ownerDocument, string data) : base(ownerDocument) => _data = data ?? string.Empty;

    /// <summary>The text of the node. Setting it raises a <see cref="MutationKind.CharacterData"/> record.</summary>
    public string Data
    {
        get => _data;
        set
        {
            // Setting the same text is still a replacement of it: a live range that was in the text moves to where the replacement puts it.
            value ??= string.Empty;
            var old = _data;
            _data = value;
            OwnerDocument?.RaiseMutation(new MutationRecord(MutationKind.CharacterData, this, [], [], OldValue: old));
        }
    }

    /// <summary>The number of UTF-16 code units in <see cref="Data"/>.</summary>
    public int Length => _data.Length;

    /// <inheritdoc/>
    public override string? TextContent
    {
        get => _data;
        set => Data = value ?? string.Empty;
    }

    /// <summary>Appends text without saying so: what a parser does while it builds a tree nobody observes yet.</summary>
    internal void AppendDataQuietly(string data) => _data += data;

    /// <summary>Appends <paramref name="data"/> to the text.</summary>
    /// <param name="data">the text to add</param>
    public void AppendData(string data) => Data = _data + data;

    /// <summary>Returns <paramref name="count"/> code units of the text from <paramref name="offset"/>.</summary>
    /// <param name="offset">where to start</param>
    /// <param name="count">how many code units, at most</param>
    /// <returns>the substring</returns>
    /// <exception cref="DomException"><paramref name="offset"/> is past the end</exception>
    public string SubstringData(int offset, int count)
    {
        CheckOffset(offset);
        return _data.Substring(offset, Math.Min(count, _data.Length - offset));
    }

    /// <summary>Replaces <paramref name="count"/> code units from <paramref name="offset"/> with <paramref name="data"/>.</summary>
    /// <param name="offset">where the replaced text starts</param>
    /// <param name="count">how many code units to replace, at most</param>
    /// <param name="data">the new text</param>
    /// <exception cref="DomException"><paramref name="offset"/> is past the end</exception>
    public void ReplaceData(int offset, int count, string data)
    {
        CheckOffset(offset);
        count = Math.Min(count, _data.Length - offset);
        Data = _data[..offset] + data + _data[(offset + count)..];
    }

    private void CheckOffset(int offset)
    {
        if (offset < 0 || offset > _data.Length)
        {
            throw new DomException(DomException.InvalidStateError, "The offset is greater than the length of the data.");
        }
    }
}

/// <summary>Text in an element, the standard's <see href="https://developer.mozilla.org/docs/Web/API/Text">Text</see>.</summary>
public partial class Text : CharacterData
{
    /// <summary>Makes a text node that belongs to no document yet (it takes on the document of the node it is added to).</summary>
    /// <param name="data">the text</param>
    public Text(string data) : base(null, data) { }

    internal Text(Document? ownerDocument, string data) : base(ownerDocument, data) { }

    /// <inheritdoc/>
    public override NodeType NodeType => NodeType.Text;

    /// <inheritdoc/>
    public override string NodeName => "#text";

    /// <summary>The text of this node and of the text nodes next to it, which the standard calls <c>wholeText</c>.</summary>
    public string WholeText
    {
        get
        {
            Node first = this;
            while (first.PreviousSibling is Text { NodeType: NodeType.Text } previous)
            {
                first = previous;
            }

            var builder = new System.Text.StringBuilder();
            for (var node = first; node is Text { NodeType: NodeType.Text } text; node = node.NextSibling!)
            {
                builder.Append(text.Data);
                if (node.NextSibling is null)
                {
                    break;
                }
            }

            return builder.ToString();
        }
    }

    internal override Node CloneSelf() => new Text(OwnerDocument, Data);
}

/// <summary>A CDATA section of an XML document, the standard's <see href="https://developer.mozilla.org/docs/Web/API/CDATASection">CDATASection</see>.</summary>
public sealed class CDataSection : Text
{
    internal CDataSection(Document? ownerDocument, string data) : base(ownerDocument, data) { }

    /// <inheritdoc/>
    public override NodeType NodeType => NodeType.CDataSection;

    /// <inheritdoc/>
    public override string NodeName => "#cdata-section";

    internal override Node CloneSelf() => new CDataSection(OwnerDocument, Data);
}

/// <summary>A comment, the standard's <see href="https://developer.mozilla.org/docs/Web/API/Comment">Comment</see>.</summary>
public sealed class Comment : CharacterData
{
    /// <summary>Makes a comment that belongs to no document yet.</summary>
    /// <param name="data">the text of the comment</param>
    public Comment(string data) : base(null, data) { }

    internal Comment(Document? ownerDocument, string data) : base(ownerDocument, data) { }

    /// <inheritdoc/>
    public override NodeType NodeType => NodeType.Comment;

    /// <inheritdoc/>
    public override string NodeName => "#comment";

    internal override Node CloneSelf() => new Comment(OwnerDocument, Data);
}

/// <summary>An XML processing instruction, the standard's <see href="https://developer.mozilla.org/docs/Web/API/ProcessingInstruction">ProcessingInstruction</see>.</summary>
public sealed class ProcessingInstruction : CharacterData
{
    internal ProcessingInstruction(Document? ownerDocument, string target, string data) : base(ownerDocument, data) => Target = target;

    /// <summary>The target: the name that follows <c>&lt;?</c>.</summary>
    public string Target { get; }

    /// <inheritdoc/>
    public override NodeType NodeType => NodeType.ProcessingInstruction;

    /// <inheritdoc/>
    public override string NodeName => Target;

    internal override Node CloneSelf() => new ProcessingInstruction(OwnerDocument, Target, Data);
}
