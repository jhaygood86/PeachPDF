using PeachBrackets.Html.Dom;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace PeachBrackets.Html
{
    /// <summary>
    /// The rules whose result for an element depends on where it stands among its siblings (<c>:last-child</c>, <c>:nth-child()</c>, <c>+</c>, <c>~</c>...), by what each can be
    /// asked of: a tag, a class or an id the compound that carries it starts with, or, for a compound that names none, what has to come before it. When a child is added to a
    /// block, the children there already keep their style unless one of these rules can match one of them; <see cref="MayReach"/> says whether one can.
    /// </summary>
    internal sealed class SiblingPositionRules
    {
        private HashSet<string>? _keys;
        private List<string>? _ancestors;
        private bool _unbounded;

        /// <summary>Whether any rule of the kind was seen.</summary>
        internal bool Any { get; private set; }

        /// <summary>A copy that more rules can be noted on without changing this one.</summary>
        internal SiblingPositionRules Clone() => new()
        {
            _keys = _keys is null ? null : new HashSet<string>(_keys, StringComparer.Ordinal),
            _ancestors = _ancestors is null ? null : [.. _ancestors],
            _unbounded = _unbounded,
            Any = Any,
        };

        /// <summary>
        /// Where, in a selector, the compound that holds the position <paramref name="at"/> starts at the top level (not inside a function's parentheses or an attribute's
        /// brackets), and where its alternative of a selector list starts.
        /// </summary>
        private static (int Compound, int Alternative) Locate(string selector, int at)
        {
            var compound = 0;
            var alternative = 0;
            var parentheses = 0;
            var brackets = 0;
            for (var i = 0; i < at; i++)
            {
                var c = selector[i];
                if (c == '\\')
                {
                    i++;
                    continue;
                }

                if (brackets > 0)
                {
                    if (c == ']')
                        brackets--;
                    continue;
                }

                if (c == '[')
                    brackets++;
                else if (c == '(')
                    parentheses++;
                else if (c == ')')
                    parentheses--;
                else if (parentheses == 0)
                {
                    if (c == ',')
                        alternative = compound = i + 1;
                    else if (char.IsWhiteSpace(c) || c is '>' or '+' or '~')
                        compound = i + 1;
                }
            }

            return (compound, alternative);
        }

        /// <summary>Notes the rules the pseudo-class pattern finds in a selector: what each pseudo-class is on, or what has to be above it when it is on any element.</summary>
        internal void NotePseudoClasses(string selector, Regex pseudoClasses)
        {
            foreach (Match match in pseudoClasses.Matches(selector))
            {
                Any = true;

                var (compound, alternative) = Locate(selector, match.Index);
                if (CssData.TryReadNamingKey(selector, compound, selector.Length, out var key, out _))
                {
                    (_keys ??= new HashSet<string>(StringComparer.Ordinal)).Add(key);
                    continue;
                }

                // Of any element, inside what comes before it: a rule with an ancestor (a descendant or child combinator) can only reach the children of an element the part
                // before it matches, or is inside one that does. Anything else (the pseudo-class alone, a sibling combinator) could reach any.
                var before = selector[alternative..compound].Trim();
                var childCombinator = before.EndsWith('>');
                if (childCombinator)
                    before = before[..^1].TrimEnd();

                var spaced = compound > alternative && char.IsWhiteSpace(selector[compound - 1]);
                if (before.Length == 0 || !(spaced || childCombinator) || before.EndsWith('+') || before.EndsWith('~') || before.Contains('('))
                {
                    _unbounded = true;
                    return;
                }

                (_ancestors ??= []).Add(before);
            }
        }

        /// <summary>
        /// Notes the sibling combinators in a selector: what a rule with <c>+</c> or <c>~</c> can be asked of is the compound after it (the later sibling is the one a new earlier
        /// sibling changes).
        /// </summary>
        internal void NoteSiblingCombinators(string selector)
        {
            var brackets = 0;
            for (var i = 0; i < selector.Length; i++)
            {
                var c = selector[i];
                if (c == '[') { brackets++; continue; }
                if (c == ']') { brackets--; continue; }
                if (brackets > 0 || c is not ('+' or '~'))
                    continue;

                var j = i + 1;
                while (j < selector.Length && char.IsWhiteSpace(selector[j])) j++;

                // The a + b of :nth-child(2n+1) is not a combinator.
                if (j < selector.Length && char.IsDigit(selector[j]))
                    continue;

                Any = true;
                if (!CssData.TryReadNamingKey(selector, j, selector.Length, out var key, out _))
                {
                    _unbounded = true;
                    return;
                }

                (_keys ??= new HashSet<string>(StringComparer.Ordinal)).Add(key);
            }
        }

        /// <summary>Whether one of the rules can match one of these children of <paramref name="owner"/>.</summary>
        internal bool MayReach(PeachBrackets.Dom.Element owner, IEnumerable<PeachBrackets.Dom.Element> siblings)
        {
            if (!Any)
                return false;

            if (_unbounded)
                return true;

            if (_ancestors is { Count: > 0 } ancestors)
            {
                foreach (var ancestor in ancestors)
                {
                    if (ElementQuery.Closest(owner, ancestor) is not null)
                        return true;
                }
            }

            if (_keys is not { Count: > 0 } keys)
                return false;

            foreach (var sibling in siblings)
            {
                var classes = sibling.ClassName.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                foreach (var key in keys)
                {
                    if (key[0] switch
                    {
                        '.' => classes.Contains(key[1..], StringComparer.Ordinal),
                        '#' => string.Equals(sibling.Id, key[1..], StringComparison.Ordinal),
                        _ => string.Equals(sibling.LocalName, key, StringComparison.OrdinalIgnoreCase),
                    })
                        return true;
                }
            }

            return false;
        }
    }
}
