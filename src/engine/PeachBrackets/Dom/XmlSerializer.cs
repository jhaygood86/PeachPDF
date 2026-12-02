using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace PeachBrackets.Dom;

/// <summary>Writes a node and what is below it as XML (the DOM Parsing Standard's <c>XMLSerializer</c>): namespace declarations are written where a name needs them, with prefixes made up when there are none.</summary>
public sealed class XmlSerializer
{
    private const string XmlNs = "http://www.w3.org/XML/1998/namespace";
    private const string XmlnsNs = "http://www.w3.org/2000/xmlns/";
    private const string XhtmlNs = "http://www.w3.org/1999/xhtml";

    private static readonly HashSet<string> VoidElements = new(StringComparer.Ordinal)
    {
        "area", "base", "basefont", "bgsound", "br", "col", "embed", "frame", "hr", "img", "input", "keygen", "link", "menuitem", "meta", "param", "source", "track", "wbr",
    };

    /// <summary>Writes a node as XML.</summary>
    /// <param name="root">the node</param>
    /// <returns>the markup</returns>
    public string SerializeToString(Node root)
    {
        ArgumentNullException.ThrowIfNull(root);
        return Serialize(root, requireWellFormed: false);
    }

    /// <summary>Writes a node as XML, refusing what XML cannot hold when <paramref name="requireWellFormed"/> is set.</summary>
    /// <param name="root">the node</param>
    /// <param name="requireWellFormed">whether a name or text XML cannot hold is an error</param>
    /// <exception cref="DomException">the node cannot be written as well-formed XML (<see cref="DomException.InvalidStateError"/>)</exception>
    public static string Serialize(Node root, bool requireWellFormed)
    {
        ArgumentNullException.ThrowIfNull(root);
        var map = new PrefixMap();
        map.Add(XmlNs, "xml");
        var output = new StringBuilder();
        WriteNode(output, root, null, map, new Counter(), requireWellFormed);
        return output.ToString();
    }

    private sealed class Counter
    {
        internal int Value = 1;
    }

    // The prefixes in scope for each namespace, the latest last.
    private sealed class PrefixMap
    {
        private readonly Dictionary<string, List<string?>> _entries = [];

        private static string Key(string? ns) => ns ?? "\0";

        internal PrefixMap Copy()
        {
            var copy = new PrefixMap();
            foreach (var (key, list) in _entries)
            {
                copy._entries[key] = [.. list];
            }

            return copy;
        }

        internal bool Has(string? ns, string? prefix) => _entries.TryGetValue(Key(ns), out var list) && list.Contains(prefix);

        internal void Add(string? ns, string? prefix)
        {
            if (_entries.TryGetValue(Key(ns), out var list))
            {
                list.Add(prefix);
            }
            else
            {
                _entries[Key(ns)] = [prefix];
            }
        }

        // The prefix to use for a namespace: the preferred one when the map knows it, else the latest one added; null when the map has none.
        internal bool TryPreferred(string? ns, string? preferred, out string? prefix)
        {
            prefix = null;
            if (!_entries.TryGetValue(Key(ns), out var list))
            {
                return false;
            }

            prefix = preferred is not null && list.Contains(preferred) ? preferred : list[^1];
            return true;
        }
    }

    private static string GeneratePrefix(PrefixMap map, string? ns, Counter index)
    {
        var prefix = "ns" + index.Value++;
        map.Add(ns, prefix);
        return prefix;
    }

    private static string EscapeText(string text) => text.Replace("&", "&amp;", StringComparison.Ordinal).Replace("<", "&lt;", StringComparison.Ordinal).Replace(">", "&gt;", StringComparison.Ordinal);

    private static string EscapeAttribute(string text) => EscapeText(text).Replace("\"", "&quot;", StringComparison.Ordinal).Replace("\t", "&#9;", StringComparison.Ordinal)
        .Replace("\n", "&#10;", StringComparison.Ordinal).Replace("\r", "&#13;", StringComparison.Ordinal);

    private static DomException Failed() => new(DomException.InvalidStateError, "The node could not be serialized as well-formed XML.");

    private static bool IsNameStart(char c) =>
        c is (>= 'A' and <= 'Z') or '_' or (>= 'a' and <= 'z') or (>= 'À' and <= 'Ö') or (>= 'Ø' and <= 'ö') or (>= 'ø' and <= '˿')
        or (>= 'Ͱ' and <= 'ͽ') or (>= 'Ϳ' and <= '῿') or (>= '‌' and <= '‍') or (>= '⁰' and <= '↏') or (>= 'Ⰰ' and <= '⿯')
        or (>= '、' and <= '퟿') or (>= '豈' and <= '﷏') or (>= 'ﷰ' and <= '�');

    private static bool IsNameChar(char c) => IsNameStart(c) || c is '-' or '.' or (>= '0' and <= '9') or '·' or (>= '̀' and <= 'ͯ') or (>= '‿' and <= '⁀');

    private static bool IsXmlLocalName(string name) => name.Length > 0 && IsNameStart(name[0]) && name.All(IsNameChar);

    // Every character is one XML allows (a surrogate pair is one).
    private static bool IsXmlChars(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                i++;
            }
            else if (!(c is '\t' or '\n' or '\r' or (>= ' ' and <= '퟿') or (>= '' and <= '�')))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsPublicId(string id) => id.All(c => c is ' ' or '\r' or '\n' or (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '-' or '\'' or '(' or ')' or '+' or ',' or '.' or '/' or ':' or '=' or '?' or ';' or '!' or '*' or '#' or '@' or '$' or '_' or '%');

    private static void WriteNode(StringBuilder output, Node node, string? contextNs, PrefixMap map, Counter index, bool wf)
    {
        switch (node)
        {
            case Element element:
                WriteElement(output, element, contextNs, map, index, wf);
                break;
            case Document or DocumentFragment:
                WriteChildren(output, node, contextNs, map, index, wf);
                break;
            case DocumentType doctype:
                if (wf && (!IsPublicId(doctype.PublicId) || doctype.SystemId.Contains('"') && doctype.SystemId.Contains('\'')))
                {
                    throw Failed();
                }

                output.Append("<!DOCTYPE ").Append(doctype.Name);
                if (doctype.PublicId.Length > 0)
                {
                    output.Append(" PUBLIC \"").Append(doctype.PublicId).Append('"');
                }
                else if (doctype.SystemId.Length > 0)
                {
                    output.Append(" SYSTEM");
                }

                if (doctype.SystemId.Length > 0)
                {
                    output.Append(" \"").Append(doctype.SystemId).Append('"');
                }

                output.Append('>');
                break;
            case CDataSection cdata:
                if (wf && (cdata.Data.Contains("]]>", StringComparison.Ordinal) || !IsXmlChars(cdata.Data)))
                {
                    throw Failed();
                }

                output.Append("<![CDATA[").Append(cdata.Data).Append("]]>");
                break;
            case Text text:
                if (wf && !IsXmlChars(text.Data))
                {
                    throw Failed();
                }

                output.Append(EscapeText(text.Data));
                break;
            case Comment comment:
                if (wf && (!IsXmlChars(comment.Data) || comment.Data.Contains("--", StringComparison.Ordinal) || comment.Data.EndsWith('-')))
                {
                    throw Failed();
                }

                output.Append("<!--").Append(comment.Data).Append("-->");
                break;
            case ProcessingInstruction instruction:
                if (wf && (instruction.Target.Contains(':') || string.Equals(instruction.Target, "xml", StringComparison.OrdinalIgnoreCase) || !IsXmlChars(instruction.Data) || instruction.Data.Contains("?>", StringComparison.Ordinal)))
                {
                    throw Failed();
                }

                output.Append("<?").Append(instruction.Target);
                if (instruction.Data.Length > 0)
                {
                    output.Append(' ').Append(instruction.Data);
                }

                output.Append("?>");
                break;
        }
    }

    private static void WriteChildren(StringBuilder output, Node node, string? contextNs, PrefixMap map, Counter index, bool wf)
    {
        foreach (var child in node.ChildNodes)
        {
            WriteNode(output, child, contextNs, map, index, wf);
        }
    }

    private static void WriteElement(StringBuilder output, Element node, string? contextNs, PrefixMap map, Counter index, bool wf)
    {
        var ns = node.NamespaceURI;
        if (wf && (node.LocalName.Contains(':') || !IsXmlLocalName(node.LocalName)))
        {
            throw Failed();
        }

        var markup = new StringBuilder("<");
        string qualifiedName;
        var skipEndTag = false;
        var ignoreNsDefinition = false;
        var localMap = map.Copy();
        var localPrefixes = new Dictionary<string, string>(StringComparer.Ordinal);

        // Record the namespace declarations the element carries.
        var attrs = node.Attributes;
        string? localDefault = null;
        foreach (var attr in attrs)
        {
            if (attr.NamespaceURI != XmlnsNs)
            {
                continue;
            }

            if (attr.Prefix is null && attr.LocalName == "xmlns")
            {
                localDefault = attr.Value;
                continue;
            }

            if (attr.Prefix == "xmlns")
            {
                var definition = attr.Value.Length == 0 ? null : attr.Value;
                if (!localMap.Has(definition, attr.LocalName))
                {
                    localMap.Add(definition, attr.LocalName);
                    localPrefixes[attr.LocalName] = attr.Value;
                }
            }
        }

        var inherited = contextNs;
        var nsAttribute = string.Empty;
        if (inherited == ns)
        {
            if (localDefault is not null)
            {
                ignoreNsDefinition = true;
            }

            qualifiedName = node.LocalName;
            markup.Append(qualifiedName);
        }
        else
        {
            var prefix = node.Prefix;
            if (localMap.TryPreferred(ns, prefix, out var candidate) && candidate is not null)
            {
                qualifiedName = candidate + ":" + node.LocalName;
                if (localDefault is not null && localDefault != XmlNs)
                {
                    inherited = localDefault.Length == 0 ? null : localDefault;
                }

                markup.Append(qualifiedName);
            }
            else if (prefix is not null)
            {
                prefix = localPrefixes.ContainsKey(prefix) ? GeneratePrefix(localMap, ns, index) : AddPrefix(localMap, ns, prefix);
                qualifiedName = prefix + ":" + node.LocalName;
                markup.Append(qualifiedName);
                nsAttribute = " xmlns:" + prefix + "=\"" + EscapeAttribute(ns ?? string.Empty) + "\"";
                if (localDefault is not null)
                {
                    inherited = localDefault.Length == 0 ? null : localDefault;
                }
            }
            else if (localDefault is null || localDefault != ns)
            {
                ignoreNsDefinition = true;
                qualifiedName = node.LocalName;
                inherited = ns;
                markup.Append(qualifiedName).Append(" xmlns=\"").Append(EscapeAttribute(ns ?? string.Empty)).Append('"');
            }
            else
            {
                qualifiedName = node.LocalName;
                inherited = ns;
                markup.Append(qualifiedName);
            }
        }

        markup.Append(nsAttribute);
        WriteAttributes(markup, attrs, localMap, index, localPrefixes, ignoreNsDefinition, wf);
        if (ns == XhtmlNs && node.FirstChild is null && VoidElements.Contains(node.LocalName))
        {
            markup.Append(" /");
            skipEndTag = true;
        }
        else if (ns != XhtmlNs && node.FirstChild is null)
        {
            markup.Append('/');
            skipEndTag = true;
        }

        markup.Append('>');
        output.Append(markup);
        if (skipEndTag)
        {
            return;
        }

        var children = ns == XhtmlNs && node.LocalName == "template" && node.Content is { } content ? content : (Node)node;
        WriteChildren(output, children, inherited, localMap, index, wf);
        output.Append("</").Append(qualifiedName).Append('>');
    }

    private static string AddPrefix(PrefixMap map, string? ns, string prefix)
    {
        map.Add(ns, prefix);
        return prefix;
    }

    private static void WriteAttributes(StringBuilder result, IReadOnlyList<Attr> attrs, PrefixMap map, Counter index, Dictionary<string, string> localPrefixes, bool ignoreNsDefinition, bool wf)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var attr in attrs)
        {
            if (wf && !seen.Add((attr.NamespaceURI ?? string.Empty) + "|" + attr.LocalName))
            {
                throw Failed();
            }

            string? candidate = null;
            var ns = attr.NamespaceURI;
            if (ns is null && attr.LocalName == "xmlns" && !wf)
            {
                continue;
            }

            if (ns is not null)
            {
                map.TryPreferred(ns, attr.Prefix, out candidate);
                if (ns == XmlnsNs)
                {
                    if (attr.Value == XmlNs || (attr.Prefix is null && ignoreNsDefinition)
                        || (attr.Prefix is not null && (!localPrefixes.TryGetValue(attr.LocalName, out var declared) || declared != attr.Value || !map.Has(attr.Value.Length == 0 ? null : attr.Value, attr.LocalName))))
                    {
                        continue;
                    }

                    if (wf && (attr.Value == XmlnsNs || attr.Value.Length == 0))
                    {
                        throw Failed();
                    }

                    if (attr.Prefix == "xmlns")
                    {
                        candidate = "xmlns";
                    }
                }
                else if (candidate is null)
                {
                    candidate = GeneratePrefix(map, ns, index);
                    result.Append(" xmlns:").Append(candidate).Append("=\"").Append(EscapeAttribute(ns)).Append('"');
                }
            }

            result.Append(' ');
            if (candidate is not null)
            {
                result.Append(candidate).Append(':');
            }

            if (wf && (attr.LocalName.Contains(':') || !IsXmlLocalName(attr.LocalName) || (attr.LocalName == "xmlns" && ns is null)))
            {
                throw Failed();
            }

            if (wf && !IsXmlChars(attr.Value))
            {
                throw Failed();
            }

            result.Append(attr.LocalName).Append("=\"").Append(EscapeAttribute(attr.Value)).Append('"');
        }
    }
}
