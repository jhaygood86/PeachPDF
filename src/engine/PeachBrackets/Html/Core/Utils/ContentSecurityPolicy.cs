using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;

namespace PeachBrackets.Html.Utils
{
    /// <summary>
    /// The part of a document's Content Security Policy (a <c>&lt;meta http-equiv="Content-Security-Policy"&gt;</c>) that decides whether its inline styles apply:
    /// the <c>style-src-elem</c> directive for <c>&lt;style&gt;</c> elements and <c>style-src-attr</c> for <c>style</c> attributes, each falling back to
    /// <c>style-src</c> and then <c>default-src</c>. A source list allows the inline style when it has <c>'unsafe-inline'</c> (and no nonce or hash), a hash
    /// of the style's text (an attribute's only with <c>'unsafe-hashes'</c>) or the element's nonce. Several policies must all allow it.
    /// </summary>
    internal sealed class ContentSecurityPolicy
    {
        private readonly List<Dictionary<string, string[]>> _policies = [];
        private readonly List<string> _raw = [];

        /// <summary>The text of each policy added, as it was written.</summary>
        public IReadOnlyList<string> RawPolicies => _raw;

        /// <summary>Adds the policy a <c>content</c> attribute carries.</summary>
        /// <param name="content">the policy text: directives separated by semicolons</param>
        public void Add(string content)
        {
            _raw.Add(content);
            var directives = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
            foreach (var directive in content.Split(';'))
            {
                var tokens = directive.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (tokens.Length > 0 && !directives.ContainsKey(tokens[0]))
                    directives[tokens[0]] = tokens[1..];
            }

            if (directives.Count > 0)
                _policies.Add(directives);
        }

        /// <summary>Whether any policy was added.</summary>
        public bool IsEmpty => _policies.Count == 0;

        /// <summary>Whether a <c>&lt;style&gt;</c> element with this text may apply.</summary>
        /// <param name="text">the element's text</param>
        /// <param name="nonce">the element's <c>nonce</c> attribute, or null</param>
        /// <returns>true when every policy allows it</returns>
        public bool AllowsStyleElement(string text, string? nonce) => Allows("style-src-elem", text, nonce, attribute: false);

        /// <summary>Whether a <c>style</c> attribute with this text may apply.</summary>
        /// <param name="text">the attribute's value</param>
        /// <returns>true when every policy allows it</returns>
        public bool AllowsStyleAttribute(string text) => Allows("style-src-attr", text, null, attribute: true);

        private bool Allows(string directive, string text, string? nonce, bool attribute)
        {
            foreach (var policy in _policies)
            {
                if (!policy.TryGetValue(directive, out var sources) && !policy.TryGetValue("style-src", out sources) && !policy.TryGetValue("default-src", out sources))
                    continue;

                if (!Matches(sources, text, nonce, attribute))
                    return false;
            }

            return true;
        }

        private static bool Matches(string[] sources, string text, string? nonce, bool attribute)
        {
            var unsafeInline = false;
            var unsafeHashes = false;
            var hasNonceOrHash = false;
            var hashed = false;
            string? bytesBase64 = null;
            foreach (var source in sources)
            {
                if (source.Equals("'unsafe-inline'", StringComparison.OrdinalIgnoreCase))
                {
                    unsafeInline = true;
                }
                else if (source.Equals("'unsafe-hashes'", StringComparison.OrdinalIgnoreCase))
                {
                    unsafeHashes = true;
                }
                else if (source.Length > 9 && source.StartsWith("'nonce-", StringComparison.OrdinalIgnoreCase) && source.EndsWith('\''))
                {
                    hasNonceOrHash = true;
                    if (!attribute && nonce is not null && nonce == source[7..^1])
                        hashed = true;
                }
                else if (TryParseHash(source, out var algorithm, out var expected))
                {
                    hasNonceOrHash = true;
                    var data = Encoding.UTF8.GetBytes(text);
                    bytesBase64 = Convert.ToBase64String(algorithm switch
                    {
                        "sha256" => SHA256.HashData(data),
                        "sha384" => SHA384.HashData(data),
                        _ => SHA512.HashData(data),
                    });
                    if (bytesBase64 == expected && (!attribute || unsafeHashes))
                        hashed = true;
                }
            }

            // A hash source only counts for an attribute when 'unsafe-hashes' is in the list, wherever it stands.
            if (attribute && unsafeHashes && !hashed)
            {
                foreach (var source in sources)
                {
                    if (TryParseHash(source, out var algorithm, out var expected))
                    {
                        var data = Encoding.UTF8.GetBytes(text);
                        var actual = Convert.ToBase64String(algorithm switch
                        {
                            "sha256" => SHA256.HashData(data),
                            "sha384" => SHA384.HashData(data),
                            _ => SHA512.HashData(data),
                        });
                        if (actual == expected)
                            hashed = true;
                    }
                }
            }

            return hashed || (unsafeInline && !(hasNonceOrHash && !attribute));
        }

        private static bool TryParseHash(string source, out string algorithm, out string value)
        {
            algorithm = string.Empty;
            value = string.Empty;
            if (source.Length < 10 || source[0] != '\'' || source[^1] != '\'')
                return false;

            var dash = source.IndexOf('-', 1);
            if (dash < 0)
                return false;

            var name = source[1..dash].ToLowerInvariant();
            if (name is not ("sha256" or "sha384" or "sha512"))
                return false;

            algorithm = name;
            value = source[(dash + 1)..^1];
            return true;
        }
    }
}
