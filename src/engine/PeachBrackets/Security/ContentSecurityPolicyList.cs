using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace PeachBrackets.Security;

/// <summary>A request or script a Content Security Policy refused, or would have refused if it were enforced: what the standard reports as a <c>SecurityPolicyViolationEvent</c>.</summary>
/// <param name="EffectiveDirective">the directive of the kind of request (<c>img-src</c>, <c>script-src-elem</c>...)</param>
/// <param name="ViolatedDirective">the directive of the policy that decided it (the effective one, or what it falls back to)</param>
/// <param name="BlockedUri">the address that was refused, <c>inline</c> or <c>eval</c></param>
/// <param name="OriginalPolicy">the policy text as it was delivered</param>
/// <param name="ReportOnly">true when the policy only reports, so the request went ahead</param>
public sealed record ContentSecurityPolicyViolation(string EffectiveDirective, string ViolatedDirective, string BlockedUri, string OriginalPolicy, bool ReportOnly);

/// <summary>
/// The Content Security Policies that govern a document: those its response headers carry, and those of its <c>&lt;meta http-equiv="Content-Security-Policy"&gt;</c> elements. Every
/// enforced policy must allow a request for it to go ahead. This is the part of Content Security Policy Level 3 that decides which pages may be framed and which a document may frame:
/// <c>frame-ancestors</c>, <c>frame-src</c> (falling back to <c>child-src</c> and then <c>default-src</c>) and <c>sandbox</c>, with the source-expression matching of the standard
/// (scheme, host with a wildcard, port, path, <c>'self'</c>, <c>'none'</c>, <c>*</c>). A policy delivered in a <c>meta</c> element does not carry <c>frame-ancestors</c> or <c>sandbox</c>
/// (the standard ignores them there) and a <c>Report-Only</c> policy is kept apart: it never blocks.
/// </summary>
public sealed class ContentSecurityPolicyList
{
    private static readonly char[] Whitespace = [' ', '\t', '\n', '\r', '\f'];

    private sealed record Policy(Dictionary<string, string[]> Directives, bool ReportOnly, string Original);

    private readonly List<Policy> _policies = [];

    /// <summary>A list with no policy: everything is allowed.</summary>
    public static ContentSecurityPolicyList Empty { get; } = new();

    /// <summary>Reads the policies of a response and of a document.</summary>
    /// <param name="headers">the response headers (names are matched without regard to case); null for none</param>
    /// <param name="metaPolicies">the <c>content</c> of each <c>meta</c> element that sets a policy; null for none</param>
    /// <returns>the policies, enforced and report-only</returns>
    public static ContentSecurityPolicyList Parse(IEnumerable<KeyValuePair<string, string[]>>? headers, IEnumerable<string>? metaPolicies = null)
    {
        var list = new ContentSecurityPolicyList();
        foreach (var (name, values) in headers ?? [])
        {
            var reportOnly = name.Equals("Content-Security-Policy-Report-Only", StringComparison.OrdinalIgnoreCase);
            if (!reportOnly && !name.Equals("Content-Security-Policy", StringComparison.OrdinalIgnoreCase))
                continue;

            foreach (var policy in values.SelectMany(v => v.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)))
                list.Add(policy, reportOnly, meta: false);
        }

        foreach (var policy in metaPolicies ?? [])
            list.Add(policy, reportOnly: false, meta: true);

        return list;
    }

    private void Add(string text, bool reportOnly, bool meta)
    {
        var directives = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var directive in text.Split(';'))
        {
            var tokens = directive.Split(Whitespace, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length == 0 || directives.ContainsKey(tokens[0]))
                continue;

            // The standard ignores these in a policy a document delivers itself.
            if (meta && tokens[0].ToLowerInvariant() is "frame-ancestors" or "sandbox" or "report-uri")
                continue;

            directives[tokens[0]] = tokens[1..];
        }

        if (directives.Count > 0)
            _policies.Add(new Policy(directives, reportOnly, text.Trim()));
    }

    /// <summary>Whether no policy was found.</summary>
    public bool IsEmpty => _policies.Count == 0;

    /// <summary>Whether an enforced policy has a <c>frame-ancestors</c> directive (and the <c>X-Frame-Options</c> header is therefore not consulted).</summary>
    public bool HasFrameAncestors => _policies.Any(p => !p.ReportOnly && p.Directives.ContainsKey("frame-ancestors"));

    /// <summary>
    /// The sandboxing flags the <c>sandbox</c> directives of the enforced policies set, or null when none has the directive. Several policies add their restrictions.
    /// </summary>
    public SandboxingFlags? Sandbox
    {
        get
        {
            SandboxingFlags? flags = null;
            foreach (var policy in _policies.Where(p => !p.ReportOnly))
            {
                if (policy.Directives.TryGetValue("sandbox", out var tokens))
                    flags = (flags ?? SandboxingFlags.None) | Sandboxing.Parse(string.Join(' ', tokens));
            }

            return flags;
        }
    }

    /// <summary>Raised for each request or script a policy refuses, or that a report-only policy would have refused.</summary>
    public event Action<ContentSecurityPolicyViolation>? Violated;

    // The directives a kind of request is checked against, the first one a policy has deciding it.
    private static string[] Chain(string effective) => effective switch
    {
        "frame-src" => ["frame-src", "child-src", "default-src"],
        "worker-src" => ["worker-src", "child-src", "script-src", "default-src"],
        "script-src-elem" or "script-src-attr" => [effective, "script-src", "default-src"],
        "style-src-elem" or "style-src-attr" => [effective, "style-src", "default-src"],
        "frame-ancestors" or "form-action" or "base-uri" or "sandbox" => [effective],
        _ => [effective, "default-src"],
    };

    // Whether every enforced policy lets the request through; each policy that refuses it (and each report-only one that would) raises Violated.
    private bool Evaluate(string effective, string blocked, Func<string[], bool> allowed)
    {
        var chain = Chain(effective);
        var ok = true;
        foreach (var policy in _policies)
        {
            string[]? sources = null;
            string? used = null;
            foreach (var name in chain)
            {
                if (policy.Directives.TryGetValue(name, out sources))
                {
                    used = name;
                    break;
                }
            }

            if (used is null || allowed(sources!))
                continue;

            Violated?.Invoke(new ContentSecurityPolicyViolation(effective, used, blocked, policy.Original, policy.ReportOnly));
            if (!policy.ReportOnly)
                ok = false;
        }

        return ok;
    }

    /// <summary>
    /// Whether the enforced <c>frame-ancestors</c> directives allow <paramref name="resource"/> to be framed by documents at <paramref name="ancestors"/>. Every ancestor, from the
    /// parent up to the top, must match each policy's source list; the path of a source plays no part.
    /// </summary>
    /// <param name="resource">where the framed document was read from</param>
    /// <param name="ancestors">the addresses of the documents around it; null stands for one with no origin (it matches nothing)</param>
    /// <returns>false when a policy forbids it</returns>
    public bool AllowsFrameAncestors(Uri resource, IReadOnlyList<Uri?> ancestors)
    {
        ArgumentNullException.ThrowIfNull(resource);
        ArgumentNullException.ThrowIfNull(ancestors);
        return Evaluate("frame-ancestors", resource.AbsoluteUri, sources => ancestors.All(a => a is not null && Matches(sources, a, resource, withPath: false)));
    }

    /// <summary>
    /// Whether the policies of the embedding document allow it to show <paramref name="frame"/> in a frame: <c>frame-src</c>, else <c>child-src</c>, else <c>default-src</c>.
    /// </summary>
    /// <param name="frame">the address the frame loads</param>
    /// <param name="self">the address of the embedding document (what <c>'self'</c> means)</param>
    /// <returns>false when a policy forbids it</returns>
    public bool AllowsFrameSource(Uri frame, Uri self) => AllowsResource("frame-src", frame, self);

    /// <summary>
    /// Whether the policies allow a request for <paramref name="url"/> of the kind <paramref name="directive"/> names: <c>img-src</c>, <c>style-src-elem</c>, <c>font-src</c>, <c>media-src</c>,
    /// <c>connect-src</c>, <c>object-src</c>, <c>worker-src</c>, <c>manifest-src</c>, <c>frame-src</c>, <c>script-src-elem</c> (an external script not told apart by a nonce, see <see cref="AllowsScript"/>)...,
    /// each falling back as the standard says.
    /// </summary>
    /// <param name="directive">the effective directive of the request</param>
    /// <param name="url">where the request goes</param>
    /// <param name="self">the address of the document making it (what <c>'self'</c> means)</param>
    /// <returns>false when an enforced policy forbids it</returns>
    public bool AllowsResource(string directive, Uri url, Uri self)
    {
        ArgumentNullException.ThrowIfNull(directive);
        ArgumentNullException.ThrowIfNull(url);
        ArgumentNullException.ThrowIfNull(self);
        return Evaluate(directive, url.AbsoluteUri, sources => Matches(sources, url, self, withPath: true));
    }

    /// <summary>Whether a form may be submitted to <paramref name="action"/> (<c>form-action</c>, which has no fallback).</summary>
    public bool AllowsFormAction(Uri action, Uri self) => AllowsResource("form-action", action, self);

    /// <summary>Whether <c>&lt;base href&gt;</c> may name <paramref name="baseUri"/> (<c>base-uri</c>, which has no fallback).</summary>
    public bool AllowsBaseUri(Uri baseUri, Uri self) => AllowsResource("base-uri", baseUri, self);

    /// <summary>Whether <c>eval</c> and the <c>Function</c> constructor may compile a string: only when <c>script-src</c> (or <c>default-src</c>) has <c>'unsafe-eval'</c>, or no policy restricts scripts.</summary>
    public bool AllowsEval() => Evaluate("script-src", "eval", sources => sources.Contains("'unsafe-eval'", StringComparer.OrdinalIgnoreCase));

    /// <summary>Whether a script may run.</summary>
    /// <param name="address">where an external script is from, or null for an inline one</param>
    /// <param name="self">the address of the document the script is in</param>
    /// <param name="nonce">the <c>nonce</c> attribute of the <c>script</c> element, or null</param>
    /// <param name="inlineText">the text of an inline script (for a hash source), or null</param>
    /// <param name="parserInserted">whether the HTML parser, not a script, put the element in the document (<c>'strict-dynamic'</c> trusts a script's own additions, not the parser's)</param>
    /// <returns>false when an enforced policy forbids it</returns>
    public bool AllowsScript(Uri? address, Uri self, string? nonce, string? inlineText, bool parserInserted = true)
    {
        ArgumentNullException.ThrowIfNull(self);
        return Evaluate("script-src-elem", address?.AbsoluteUri ?? "inline", sources =>
        {
            if (nonce is { Length: > 0 } && sources.Contains("'nonce-" + nonce + "'", StringComparer.Ordinal))
                return true;

            var strict = sources.Contains("'strict-dynamic'", StringComparer.OrdinalIgnoreCase);
            if (inlineText is not null && HashMatches(sources, inlineText))
                return true;

            if (address is null)
            {
                var guarded = strict || sources.Any(s => s.StartsWith("'nonce-", StringComparison.OrdinalIgnoreCase) || s.StartsWith("'sha", StringComparison.OrdinalIgnoreCase));
                return !guarded && sources.Contains("'unsafe-inline'", StringComparer.OrdinalIgnoreCase);
            }

            // 'strict-dynamic' trusts what a trusted script adds, and stops the host sources from deciding anything.
            return strict ? !parserInserted : Matches(sources, address, self, withPath: true);
        });
    }

    private static bool HashMatches(string[] sources, string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        foreach (var source in sources)
        {
            if (!source.StartsWith('\'') || !source.EndsWith('\''))
                continue;

            var inner = source[1..^1];
            var dash = inner.IndexOf('-');
            if (dash < 0)
                continue;

            var digest = inner[..dash].ToLowerInvariant() switch
            {
                "sha256" => SHA256.HashData(bytes),
                "sha384" => SHA384.HashData(bytes),
                "sha512" => SHA512.HashData(bytes),
                _ => null,
            };

            if (digest is not null && Convert.ToBase64String(digest) == inner[(dash + 1)..])
                return true;
        }

        return false;
    }

    private static bool IsNone(string[] sources) => sources.Length == 0 || sources.All(s => s.Equals("'none'", StringComparison.OrdinalIgnoreCase));

    private static bool Matches(string[] sources, Uri url, Uri self, bool withPath)
    {
        if (IsNone(sources))
            return false;

        foreach (var source in sources)
        {
            if (source == "*")
            {
                // A wildcard matches the network schemes, and the scheme of the protected resource itself.
                if (url.Scheme is "http" or "https" or "ftp" or "ws" or "wss" || url.Scheme.Equals(self.Scheme, StringComparison.OrdinalIgnoreCase))
                    return true;

                continue;
            }

            if (source.Equals("'self'", StringComparison.OrdinalIgnoreCase))
            {
                if (SameOrigin(url, self))
                    return true;

                continue;
            }

            if (source.StartsWith('\''))
                continue;

            if (source.EndsWith(':'))
            {
                if (SchemeMatches(source[..^1].ToLowerInvariant(), url.Scheme.ToLowerInvariant()))
                    return true;

                continue;
            }

            if (HostSourceMatches(source, url, self, withPath))
                return true;
        }

        return false;
    }

    // 'self' is the origin of the protected resource, and a page may move from http to https and ws to wss.
    private static bool SameOrigin(Uri url, Uri self)
    {
        if (!url.Host.Equals(self.Host, StringComparison.OrdinalIgnoreCase))
            return false;

        if (url.Scheme.Equals(self.Scheme, StringComparison.OrdinalIgnoreCase))
            return url.Port == self.Port;

        return (self.Scheme, url.Scheme) is ("http", "https") or ("ws", "wss") or ("http", "wss") or ("ws", "https") && url.Port == DefaultPort(url.Scheme) && self.Port == DefaultPort(self.Scheme);
    }

    private static bool SchemeMatches(string wanted, string actual) =>
        wanted == actual || (wanted, actual) is ("http", "https") or ("ws", "wss") or ("ws", "https") or ("http", "wss");

    private static int DefaultPort(string scheme) => scheme switch { "http" => 80, "https" => 443, "ftp" => 21, "ws" => 80, "wss" => 443, _ => -1 };

    private static bool HostSourceMatches(string source, Uri url, Uri self, bool withPath)
    {
        var text = source;
        string? scheme = null;
        var schemeEnd = text.IndexOf("://", StringComparison.Ordinal);
        if (schemeEnd >= 0)
        {
            scheme = text[..schemeEnd].ToLowerInvariant();
            text = text[(schemeEnd + 3)..];
        }

        string path = string.Empty;
        var slash = text.IndexOf('/');
        if (slash >= 0)
        {
            path = text[slash..];
            text = text[..slash];
        }

        string? port = null;
        var colon = text.LastIndexOf(':');
        if (colon >= 0 && !text.EndsWith(']'))
        {
            port = text[(colon + 1)..];
            text = text[..colon];
        }

        scheme ??= self.Scheme.ToLowerInvariant();
        if (!SchemeMatches(scheme, url.Scheme.ToLowerInvariant()))
            return false;

        var host = url.IdnHost.ToLowerInvariant();
        var wanted = text.ToLowerInvariant();
        var hostMatches = wanted == "*" || (wanted.StartsWith("*.", StringComparison.Ordinal) ? host.EndsWith(wanted[1..], StringComparison.Ordinal) : wanted == host);
        if (!hostMatches)
            return false;

        if (port is null)
        {
            if (url.Port != DefaultPort(scheme) && !(scheme is "http" or "ws" && url.Port == DefaultPort(url.Scheme)))
                return false;
        }
        else if (port != "*" && !(int.TryParse(port, out var number) && number == url.Port))
        {
            return false;
        }

        if (!withPath || path.Length == 0 || path == "/")
            return true;

        var actual = Uri.UnescapeDataString(url.AbsolutePath);
        var expected = Uri.UnescapeDataString(path);
        return expected.EndsWith('/') ? actual.StartsWith(expected, StringComparison.Ordinal) : actual == expected;
    }
}
