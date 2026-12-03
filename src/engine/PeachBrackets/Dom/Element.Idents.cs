using PeachBrackets.Html.Utils;
using System;
using System.Collections.Generic;

namespace PeachBrackets.Dom;

public partial class Element
{
    private SelectorIdents? _idents;

    /// <summary>
    /// The case-folded hashes (<see cref="IdentHash"/>) of the tag name, the <c>id</c>, each class token and each attribute name, which the indexed rule set probes with for every element it matches.
    /// Worked out once and dropped by every change to the element's attributes. While the cascade matches the element against attributes it does not have (a host's override, a resolved
    /// <c>dir</c>) they are made afresh and not kept, so a reader never sees a stale one.
    /// </summary>
    internal SelectorIdents Idents => ReadsOwnAttributesOnly ? _idents ??= SelectorIdents.Of(this) : SelectorIdents.Of(this);

    private bool ReadsOwnAttributesOnly =>
        !(MatchingOverrides is { } overrides && overrides.ContainsKey(this)) && !(ResolvedDirection is not null && ResolveDirectionForMatching);

    internal sealed class SelectorIdents
    {
        private static readonly uint[] None = [];

        internal uint TagHash { get; private init; }
        internal uint IdHash { get; private init; }
        internal uint[] ClassHashes { get; private init; } = None;
        internal uint[] AttributeNameHashes { get; private init; } = None;

        internal bool HasClass(uint hash)
        {
            foreach (var h in ClassHashes)
                if (h == hash) return true;
            return false;
        }

        internal static SelectorIdents Of(Element element)
        {
            // What the matcher reads is SelectorAttribute, so the hashes are of what it answers (an override or a resolved direction stands in for the attribute).
            var id = element.SelectorAttribute("id");
            var classes = element.SelectorAttribute("class");

            var names = new List<uint>(element._attributes.Count + 1);
            foreach (var attribute in element._attributes)
                names.Add(IdentHash.Of(attribute.Name));

            if (!element.ReadsOwnAttributesOnly)
            {
                if (MatchingOverrides is { } overrides && overrides.TryGetValue(element, out var changes))
                    foreach (var changed in changes.Keys)
                        names.Add(IdentHash.Of(changed));
                if (element.ResolvedDirection is not null && ResolveDirectionForMatching) names.Add(IdentHash.Of("dir"));
            }

            // An XHTML document says the language with xml:lang as well as, or instead of, lang (SelectorAttribute answers lang from it).
            if (element.OwnerDocument is { ContentType: "application/xhtml+xml" })
                names.Add(IdentHash.Of("lang"));

            return new SelectorIdents
            {
                TagHash = IdentHash.Of(element.LocalName),
                IdHash = IdentHash.Of(id),
                ClassHashes = HashTokens(classes),
                AttributeNameHashes = names.Count == 0 ? None : [.. names],
            };
        }

        private static uint[] HashTokens(string? value)
        {
            if (string.IsNullOrEmpty(value)) return None;

            var count = 0;
            foreach (var _ in new SpaceSeparatedTokens(value)) count++;
            if (count == 0) return None;

            var hashes = new uint[count];
            var i = 0;
            foreach (var token in new SpaceSeparatedTokens(value)) hashes[i++] = IdentHash.Of(token);
            return hashes;
        }
    }
}
