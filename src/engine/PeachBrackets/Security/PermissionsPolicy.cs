using System;
using System.Collections.Generic;
using System.Linq;

namespace PeachBrackets.Security;

/// <summary>
/// The Permissions Policy of a document: what its <c>Permissions-Policy</c> header allows, and what the frames around it let through (the <c>allow</c> attribute of each, and the policy of the document
/// that holds it). A feature is available to a document when its own header allows it for its origin and, if it is in a frame, the embedder's policy and the frame's <c>allow</c> attribute both
/// let it through. A feature with no allowlist is allowed to the document's own origin only (<c>'self'</c>).
/// </summary>
public sealed class PermissionsPolicy
{
    private readonly Uri _origin;
    private readonly PermissionsPolicy? _parent;
    private readonly Dictionary<string, Allowlist> _declared;
    private readonly Dictionary<string, Allowlist> _container;
    private readonly Uri? _frameSource;

    private sealed record Allowlist(bool All, bool Self, bool Source, IReadOnlyList<Uri> Origins);

    private PermissionsPolicy(Uri origin, PermissionsPolicy? parent, Dictionary<string, Allowlist> declared, Dictionary<string, Allowlist> container, Uri? frameSource)
    {
        _origin = origin;
        _parent = parent;
        _declared = declared;
        _container = container;
        _frameSource = frameSource;
    }

    /// <summary>The policy of a top-level document.</summary>
    /// <param name="origin">the address the document was served from (its origin is what <c>'self'</c> means)</param>
    /// <param name="header">the value of the <c>Permissions-Policy</c> header (several fields joined by commas), or null</param>
    public static PermissionsPolicy ForTopLevel(Uri origin, string? header)
    {
        ArgumentNullException.ThrowIfNull(origin);
        return new PermissionsPolicy(origin, null, ParseHeader(header), [], null);
    }

    /// <summary>The policy of the document a frame of this one shows.</summary>
    /// <param name="frameOrigin">the address the framed document was served from</param>
    /// <param name="header">its <c>Permissions-Policy</c> header, or null</param>
    /// <param name="allow">the <c>allow</c> attribute of the frame, or null</param>
    /// <param name="allowFullscreen">whether the frame has the <c>allowfullscreen</c> attribute</param>
    /// <param name="frameSource">the address the frame's <c>src</c> names (what <c>'src'</c> means in <paramref name="allow"/>); null for a frame with none</param>
    public PermissionsPolicy ForFrame(Uri frameOrigin, string? header, string? allow, bool allowFullscreen, Uri? frameSource)
    {
        ArgumentNullException.ThrowIfNull(frameOrigin);
        var container = ParseAllow(allow, _origin);
        if (allowFullscreen && !container.ContainsKey("fullscreen"))
            container["fullscreen"] = new Allowlist(true, false, false, []);

        return new PermissionsPolicy(frameOrigin, this, ParseHeader(header), container, frameSource);
    }

    /// <summary>Whether the feature is available to the document itself.</summary>
    public bool IsAllowed(string feature) => IsAllowedFor(feature, _origin);

    /// <summary>Whether the feature is available to content of <paramref name="origin"/> in this document (a frame it holds, say).</summary>
    public bool IsAllowedFor(string feature, Uri origin)
    {
        ArgumentNullException.ThrowIfNull(feature);
        ArgumentNullException.ThrowIfNull(origin);
        if (!(_declared.TryGetValue(feature, out var declared) ? Matches(declared, origin, _origin, null) : DefaultsToAll(feature) || SameOrigin(origin, _origin)))
            return false;

        if (_parent is null)
            return true;

        // The embedder must have the feature itself and, if its header names the feature, name this document's origin; the allow attribute of the frame must let it through too
        // (by default: to a document of the embedder's own origin).
        var parentOrigin = _parent._origin;
        var container = _container.TryGetValue(feature, out var listed) ? Matches(listed, _origin, parentOrigin, _frameSource) : DefaultsToAll(feature) || SameOrigin(_origin, parentOrigin);
        return container && _parent.Delegates(feature, _origin);
    }

    // Whether this document has the feature and may hand it to content of another origin: a header that names the feature must list that origin, one that does not leaves it to the frame's allow attribute.
    private bool Delegates(string feature, Uri origin) =>
        IsAllowed(feature) && (!_declared.TryGetValue(feature, out var declared) || Matches(declared, origin, _origin, null));

    /// <summary>The features this policy or the policies around it name.</summary>
    public IReadOnlyCollection<string> Features => [.. _declared.Keys.Concat(_container.Keys).Concat(_parent?.Features ?? []).Distinct()];

    // The features whose default allowlist is * rather than 'self'.
    private static bool DefaultsToAll(string feature) => feature is "sync-xhr" or "picture-in-picture";

    private static bool SameOrigin(Uri a, Uri b) => a.Scheme == b.Scheme && a.IdnHost.Equals(b.IdnHost, StringComparison.OrdinalIgnoreCase) && a.Port == b.Port;

    private static bool Matches(Allowlist list, Uri origin, Uri self, Uri? source) =>
        list.All || (list.Self && SameOrigin(origin, self)) || (list.Source && source is not null && SameOrigin(origin, source)) || list.Origins.Any(o => SameOrigin(origin, o));

    // A Structured Fields dictionary: feature=(self "https://a.test"), other=*, third=self, off=().
    private static Dictionary<string, Allowlist> ParseHeader(string? header)
    {
        var result = new Dictionary<string, Allowlist>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(header))
            return result;

        foreach (var member in SplitTop(header))
        {
            var equals = member.IndexOf('=');
            if (equals <= 0)
                continue;

            var name = member[..equals].Trim();
            var value = member[(equals + 1)..].Trim();
            var tokens = value.StartsWith('(') && value.EndsWith(')') ? Tokens(value[1..^1]) : [value];
            result[name] = Build(tokens.Select(t => t.StartsWith('"') && t.EndsWith('"') && t.Length >= 2 ? (Quoted: true, Text: t[1..^1]) : (Quoted: false, Text: t)));
        }

        return result;
    }

    // The allow attribute: features separated by semicolons, each with its allowlist ('self', 'src', 'none', *, origins); no allowlist means 'src'.
    private static Dictionary<string, Allowlist> ParseAllow(string? allow, Uri embedder)
    {
        var result = new Dictionary<string, Allowlist>(StringComparer.Ordinal);
        foreach (var directive in (allow ?? string.Empty).Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = directive.Split([' ', '\t', '\n', '\r', '\f'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0)
                continue;

            result[parts[0]] = parts.Length == 1
                ? new Allowlist(false, false, true, [])
                : Build(parts[1..].Select(p => p.StartsWith('\'') ? (Quoted: false, Text: p.Trim('\'')) : (Quoted: false, Text: p)));
        }

        return result;
    }

    private static Allowlist Build(IEnumerable<(bool Quoted, string Text)> tokens)
    {
        bool all = false, self = false, source = false;
        var origins = new List<Uri>();
        foreach (var (quoted, text) in tokens)
        {
            if (!quoted && text == "*")
                all = true;
            else if (!quoted && text == "self")
                self = true;
            else if (!quoted && text == "src")
                source = true;
            else if (!quoted && text == "none")
                continue;
            else if (Uri.TryCreate(text, UriKind.Absolute, out var origin) && origin.Scheme is "http" or "https")
                origins.Add(origin);
        }

        return new Allowlist(all, self, source, origins);
    }

    private static IEnumerable<string> SplitTop(string text)
    {
        var depth = 0;
        var quoted = false;
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            switch (text[i])
            {
                case '"': quoted = !quoted; break;
                case '(' when !quoted: depth++; break;
                case ')' when !quoted: depth--; break;
                case ',' when !quoted && depth == 0:
                    yield return text[start..i].Trim();
                    start = i + 1;
                    break;
            }
        }

        yield return text[start..].Trim();
    }

    private static List<string> Tokens(string inner)
    {
        var tokens = new List<string>();
        var i = 0;
        while (i < inner.Length)
        {
            if (char.IsWhiteSpace(inner[i]))
            {
                i++;
                continue;
            }

            var end = i;
            if (inner[i] == '"')
            {
                end = inner.IndexOf('"', i + 1);
                end = end < 0 ? inner.Length - 1 : end;
                tokens.Add(inner[i..(end + 1)]);
                i = end + 1;
            }
            else
            {
                while (end < inner.Length && !char.IsWhiteSpace(inner[end]))
                    end++;

                tokens.Add(inner[i..end]);
                i = end;
            }
        }

        return tokens;
    }
}
