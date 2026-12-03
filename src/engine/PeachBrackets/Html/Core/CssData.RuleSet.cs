using PeachBrackets.Css;
using PeachBrackets.Html.Dom;
using PeachBrackets.Html.Utils;
using System;
using System.Collections.Generic;
using System.Linq;

namespace PeachBrackets.Html
{
    // The indexed rule set: every style rule split into one RuleData per selector alternative, each filed under exactly one hashed bucket by the
    // most selective thing its subject compound asks for, and each holding its selector as a flat chain read from the subject toward the
    // ancestors. It is built by the same IndexRules walk as the string-keyed index (so @media, @layer, @container, @supports, nesting and
    // @starting-style are decided in one place) and answers the same question through GatherMatchedRulesIndexed.
    internal sealed partial class CssData
    {
        // The set being built is per thread, not per CssData: the shared default style sheet can be indexed by several threads at once, each building its
        // own copy that it publishes when done (as the string-keyed dictionaries are), and a field shared between them corrupted one set under two writers.
        [ThreadStatic] private static RuleSet? _indexingRuleSet;
        private RuleSet? _ruleSet;

        /// <summary>The indexed rule set, built with the string-keyed index.</summary>
        internal RuleSet IndexedRuleSet
        {
            get
            {
                EnsureIndex();
                return _ruleSet!;
            }
        }

        /// <summary>
        /// One compound selector of a rule, with the identifiers a node must carry for it to match at all. The identifiers are worked out only
        /// from the compound's own simple selectors (never from inside <c>:not()</c>/<c>:is()</c>/<c>:has()</c>), so a node that lacks one
        /// cannot match, whatever else is true of it.
        /// </summary>
        internal readonly struct SelectorStep
        {
            internal SelectorStep(ISelector compound, string? combinator, uint tagHash, uint idHash, uint[]? classHashes, bool endsWithPseudoElement)
            {
                Compound = compound;
                Combinator = combinator;
                TagHash = tagHash;
                IdHash = idHash;
                ClassHashes = classHashes;
                EndsWithPseudoElement = endsWithPseudoElement;
            }

            internal ISelector Compound { get; }

            /// <summary>The combinator that leads from the step before this one (nearer the subject) to this one; null on the subject.</summary>
            internal string? Combinator { get; }

            internal uint TagHash { get; }

            internal uint IdHash { get; }

            internal uint[]? ClassHashes { get; }

            internal bool EndsWithPseudoElement { get; }

            /// <summary>
            /// <see cref="MayMatch(ICssDomNode)"/> for a box with a source element, from the identifiers its tag already holds, with no call through the interface.
            /// </summary>
            internal bool MayMatch(HtmlTag.TagIdents idents)
            {
                if (TagHash != 0 && idents.TagHash != TagHash) return false;
                if (IdHash != 0 && idents.IdHash != IdHash) return false;
                if (ClassHashes is { } classes)
                {
                    foreach (var hash in classes)
                        if (!idents.HasClass(hash)) return false;
                }

                return true;
            }

            /// <summary>Whether <paramref name="node"/> carries every identifier the compound requires. False proves no match; true proves nothing.</summary>
            internal bool MayMatch(ICssDomNode node)
            {
                if (TagHash != 0 && node.TagHash != TagHash) return false;
                if (IdHash != 0 && node.IdHash != IdHash) return false;
                if (ClassHashes is { } classes)
                {
                    foreach (var hash in classes)
                        if (!node.HasClassHash(hash)) return false;
                }

                return true;
            }
        }

        /// <summary>
        /// One selector alternative of a style rule, ready to match. A rule with a comma-separated list has one per alternative, all sharing
        /// the rule's <see cref="IndexedRule"/>.
        /// </summary>
        internal sealed class RuleData
        {
            internal RuleData(int id, IndexedRule indexed, ISelector alternative, SelectorStep[] chain, bool unmatchable, bool lonePseudoClassRule)
            {
                Id = id;
                Indexed = indexed;
                Alternative = alternative;
                Chain = chain;
                Unmatchable = unmatchable;
                LonePseudoClassRule = lonePseudoClassRule;
            }

            /// <summary>Position in the order the rule set was built; names this alternative for caches keyed on the rules that matched.</summary>
            internal int Id { get; }

            internal IndexedRule Indexed { get; }

            /// <summary>The selector alternative this entry stands for.</summary>
            internal ISelector Alternative { get; }

            /// <summary>The steps from the subject (index 0) toward the ancestors and preceding siblings.</summary>
            internal SelectorStep[] Chain { get; }

            /// <summary>An entry whose chain holds a hole (a combinator with no selector), which no node can satisfy.</summary>
            internal bool Unmatchable { get; }

            /// <summary>Whether the whole rule (not just this alternative) is a lone <c>:hover</c>/<c>:active</c>, which Quirks Mode 4.1 treats specially.</summary>
            internal bool LonePseudoClassRule { get; }

            internal ISelector Subject => Alternative;

            /// <summary>Whether this alternative matches <paramref name="node"/>.</summary>
            internal bool Matches(ICssDomNode node)
            {
                if (Unmatchable) return false;
                if (LonePseudoClassRule) return DoesRuleSelectorMatch(Indexed.Rule.Selector, node);
                return MatchesChain(Chain, node);
            }
        }

        /// <summary>One selector alternative of a <c>querySelector</c> argument, compiled to a chain (see <see cref="ElementQuery"/>).</summary>
        internal sealed class CompiledSelector(SelectorStep[] chain)
        {
            internal SelectorStep[] Chain { get; } = chain;
        }

        // The element a selector's :scope stands for while a query runs (Selectors 4 §6.1: the element the query was made on); null everywhere else, where
        // :scope is the document's root element, which is what a style sheet's :scope means.
        [ThreadStatic] private static ICssDomNode? _scopeElement;

        /// <summary>Makes <paramref name="scope"/> what <c>:scope</c> means to selectors matched on this thread, until the returned value is disposed.</summary>
        internal static ScopeBinding BindScope(ICssDomNode scope) => new(scope);

        /// <summary>Holds a <c>:scope</c> binding (see <see cref="BindScope"/>).</summary>
        internal readonly ref struct ScopeBinding
        {
            private readonly ICssDomNode? _saved;

            internal ScopeBinding(ICssDomNode scope)
            {
                _saved = _scopeElement;
                _scopeElement = scope;
            }

            public void Dispose() => _scopeElement = _saved;
        }

        /// <summary>
        /// Compiles the alternatives of a selector list for matching elements of a document, as <c>querySelectorAll</c> does. An alternative that
        /// ends in a pseudo-element is left out: such a selector matches no element (it would only describe a box that is generated), and
        /// matching one must not make the box.
        /// </summary>
        internal static CompiledSelector[] CompileForQuery(ISelector selector)
        {
            var alternatives = new List<CompiledSelector>();
            foreach (var alternative in selector is ListSelector list ? list : [selector])
            {
                var (chain, unmatchable) = RuleSet.CompileAlternative(alternative, forElementsOnly: true);
                if (unmatchable || chain.Any(step => step.EndsWithPseudoElement)) continue;
                alternatives.Add(new CompiledSelector(chain));
            }

            return [.. alternatives];
        }

        /// <summary>The right-to-left match of a flat chain, with the same meaning as <see cref="DoesSelectorMatch(ComplexSelector, ICssDomNode?)"/>.</summary>
        /// <param name="chain">The steps from the subject toward the ancestors.</param>
        /// <param name="node">The element to match.</param>
        /// <param name="subjectPrefiltered">Whether the caller has already checked the subject's identifiers (<see cref="SelectorStep.MayMatch(HtmlTag.TagIdents)"/>).</param>
        /// <param name="subjectAssumed">Whether the subject is taken to match without being asked, so only the steps above it (its ancestors and preceding siblings) are matched.</param>
        internal static bool MatchesChain(SelectorStep[] chain, ICssDomNode node, bool subjectPrefiltered = false, bool subjectAssumed = false)
        {
            if (chain.Length == 0) return true;

            ICssDomNode? currentRef = node;

            ref readonly var subject = ref chain[0];

            // An element whose match says which pseudo-elements it has: a subject that ends in one is matched without it, and the element has the pseudo-element only if the steps
            // above match too (the same rule as the tree matcher's DoesSelectorMatch(ComplexSelector)).
            string? pendingPseudo = null;
            if (node is PeachBrackets.Dom.Element { PseudoMatch: not null } pseudoOwner && subject.EndsWithPseudoElement)
            {
                PseudoElementSelector? pseudoSubject = null;
                if (subject.Compound is CompoundSelector { Length: > 0 } pseudoCompound && pseudoCompound[pseudoCompound.Length - 1] is PseudoElementSelector compoundSubject)
                {
                    if (!SubjectWithoutPseudoElementMatches(pseudoCompound, pseudoOwner)) return false;
                    pseudoSubject = compoundSubject;
                }

                if (pseudoSubject is not null)
                {
                    if (!subjectPrefiltered && !subject.MayMatch(node)) return false;
                    pendingPseudo = pseudoSubject.Name;
                }
            }

            if (pendingPseudo is null && !subjectAssumed && ((!subjectPrefiltered && !subject.MayMatch(node)) || !DoesSelectorMatch(subject.Compound, node))) return false;

            // See the same step of the tree matcher: once a pseudo-element box has matched, the owner it stands for is the reference node.
            if (currentRef is CssBox { IsPseudoElement: true } pseudoRef && subject.EndsWithPseudoElement)
                currentRef = pseudoRef.ParentBox;
            else if (currentRef is PeachBrackets.Dom.PseudoElement virtualRef && subject.EndsWithPseudoElement)
                currentRef = (ICssDomNode?)virtualRef.Via ?? virtualRef.Originating;

            for (var i = 1; i < chain.Length; i++)
            {
                ref readonly var step = ref chain[i];
                if (currentRef is null) return false;

                switch (step.Combinator)
                {
                    case ">":
                        currentRef = currentRef.Parent;
                        if (currentRef is null || !step.MayMatch(currentRef) || !DoesSelectorMatch(step.Compound, currentRef)) return false;
                        break;

                    case " " or null:
                        currentRef = currentRef.Parent;
                        while (currentRef is not null && !(step.MayMatch(currentRef) && DoesSelectorMatch(step.Compound, currentRef)))
                            currentRef = currentRef.Parent;
                        if (currentRef is null) return false;
                        break;

                    case "+":
                    {
                        var parent = currentRef.Parent;
                        if (parent is null) return false;

                        var previous = PrecedingElementSibling(parent.Children, currentRef);
                        if (previous is null) return false;
                        currentRef = previous;
                        if (!step.MayMatch(currentRef) || !DoesSelectorMatch(step.Compound, currentRef)) return false;
                        break;
                    }

                    case "~":
                    {
                        var parent = currentRef.Parent;
                        if (parent is null) return false;

                        IReadOnlyList<ICssDomNode> children = parent.Children;
                        int at;
                        if (SiblingIndex.For(children, currentRef.NameComparison) is { } index
                            && index.IndexOf(currentRef) is var indexedAt and >= 0)
                        {
                            children = index.Elements;
                            at = indexedAt;
                        }
                        else
                        {
                            at = ChildIndexOf(children, currentRef);
                        }

                        if (at <= 0) return false;

                        ICssDomNode? match = null;
                        for (var j = at - 1; j >= 0; j--)
                        {
                            var sibling = children[j];
                            if (sibling.TagName is null) continue;
                            if (!step.MayMatch(sibling) || !DoesSelectorMatch(step.Compound, sibling)) continue;
                            match = sibling;
                            break;
                        }

                        if (match is null) return false;
                        currentRef = match;
                        break;
                    }

                    default:
                        return false;
                }
            }

            if (pendingPseudo is not null)
            {
                ((PeachBrackets.Dom.Element)node).PseudoMatch!.Names.Add(pendingPseudo);
                return false;
            }

            return true;
        }

        /// <summary>
        /// The style rules of a document split by what their subject compound asks for: <see cref="IdRules"/>, then <see cref="ClassRules"/>, then
        /// <see cref="TagRules"/>, then <see cref="AttributeRules"/>, and <see cref="UniversalRules"/> for whatever has none of them. An entry sits in
        /// exactly one bucket.
        /// </summary>
        internal sealed class RuleSet
        {
            private int _nextId;

            internal Dictionary<uint, List<RuleData>> IdRules { get; } = [];
            internal Dictionary<uint, List<RuleData>> ClassRules { get; } = [];
            internal Dictionary<uint, List<RuleData>> TagRules { get; } = [];
            internal Dictionary<uint, List<RuleData>> AttributeRules { get; } = [];
            internal List<RuleData> UniversalRules { get; } = [];

            /// <summary>The number of <see cref="RuleData"/> entries.</summary>
            internal int Count => _nextId;

            /// <summary>A copy more rules can be filed in without changing this one (the entries are shared; they never change).</summary>
            internal RuleSet Clone()
            {
                var copy = new RuleSet { _nextId = _nextId };
                CopyBuckets(IdRules, copy.IdRules);
                CopyBuckets(ClassRules, copy.ClassRules);
                CopyBuckets(TagRules, copy.TagRules);
                CopyBuckets(AttributeRules, copy.AttributeRules);
                copy.UniversalRules.AddRange(UniversalRules);
                return copy;
            }

            private static void CopyBuckets(Dictionary<uint, List<RuleData>> from, Dictionary<uint, List<RuleData>> to)
            {
                to.EnsureCapacity(from.Count);
                foreach (var (hash, list) in from)
                    to[hash] = [.. list];
            }

            /// <summary>Splits a rule into its selector alternatives and files each.</summary>
            internal void Add(IndexedRule indexed)
            {
                var selector = indexed.Rule.Selector;
                var lone = selector is PseudoClassSelector;

                if (selector is ListSelector list)
                {
                    foreach (var alternative in list)
                        AddAlternative(indexed, alternative, lonePseudoClassRule: false);
                }
                else
                {
                    AddAlternative(indexed, selector, lone);
                }
            }

            private void AddAlternative(IndexedRule indexed, ISelector alternative, bool lonePseudoClassRule)
            {
                var (chain, unmatchable) = Compile(alternative);
                var data = new RuleData(_nextId++, indexed, alternative, chain, unmatchable, lonePseudoClassRule);

                var keys = new List<(SelectorBucketKind Kind, string Key)>(1);
                CollectIndexKeys(alternative, keys);

                // One bucket: a nested list (the one case with several keys) falls back to the universal bucket, which can only over-gather.
                if (keys.Count == 1)
                {
                    var (kind, key) = keys[0];
                    switch (kind)
                    {
                        case SelectorBucketKind.Id: File(IdRules, IdentHash.Of(key), data); return;
                        case SelectorBucketKind.Class: File(ClassRules, IdentHash.Of(key), data); return;
                        case SelectorBucketKind.Tag: File(TagRules, IdentHash.Of(key), data); return;
                    }

                    if (AttributeNameOfSubject(alternative) is { } attribute)
                    {
                        File(AttributeRules, IdentHash.Of(attribute), data);
                        return;
                    }
                }

                UniversalRules.Add(data);
            }

            private static void File(Dictionary<uint, List<RuleData>> bucket, uint hash, RuleData data)
            {
                if (!bucket.TryGetValue(hash, out var list))
                    bucket[hash] = list = [];
                list.Add(data);
            }

            /// <summary>The attribute name an attribute selector in the subject compound asks about, when the subject has no pseudo-element.</summary>
            private static string? AttributeNameOfSubject(ISelector alternative)
            {
                var subject = alternative is ComplexSelector complex ? complex.Subject : alternative;
                switch (subject)
                {
                    case AttrSelectorBase attr:
                        return attr.Attribute;

                    case CompoundSelector compound:
                        string? found = null;
                        for (var i = 0; i < compound.Length; i++)
                        {
                            var member = compound[i];
                            if (member is PseudoElementSelector or FirstChildSelector) return null;
                            if (found is null && member is AttrSelectorBase attribute && !string.IsNullOrEmpty(attribute.Attribute)) found = attribute.Attribute;
                        }

                        return found;

                    default:
                        return null;
                }
            }

            internal static (SelectorStep[] Chain, bool Unmatchable) CompileAlternative(ISelector alternative, bool forElementsOnly) => Compile(alternative, forElementsOnly);

            private static (SelectorStep[] Chain, bool Unmatchable) Compile(ISelector alternative, bool forElementsOnly = false)
            {
                if (alternative is ComplexSelector complex)
                {
                    var length = complex.Length;
                    var chain = new SelectorStep[length];
                    for (var i = 0; i < length; i++)
                    {
                        // Entry j holds the combinator between entry j and entry j+1; the step at chain index k = length-1-j is reached from k-1 through it.
                        var entry = complex[length - 1 - i];
                        if (entry.Selector is null) return ([], true);
                        chain[i] = StepOf(entry.Selector, i == 0 ? null : entry.Delimiter, forElementsOnly);
                    }

                    return (chain, false);
                }

                return ([StepOf(alternative, null, forElementsOnly)], false);
            }

            /// <param name="compound">The compound selector of this step.</param>
            /// <param name="combinator">The combinator that leads to this step from the one nearer the subject; null for the subject.</param>
            /// <param name="forElementsOnly">
            /// Whether the nodes the chain will be asked about are all real elements (a query), never a box generated for a pseudo-element, whose own tag is
            /// null and which a compound with <c>:first-child</c> is matched against through its owner. Then the tag, id and class of such a compound are
            /// necessary conditions like any other's.
            /// </param>
            private static SelectorStep StepOf(ISelector compound, string? combinator, bool forElementsOnly)
            {
                uint tag = 0, id = 0;
                List<uint>? classes = null;
                var skip = false;

                void Take(ISelector member)
                {
                    switch (member)
                    {
                        case PseudoElementSelector:
                        case FirstChildSelector when !forElementsOnly:
                            // These match through the owning box, whose own names are not the ones the compound's other members read.
                            skip = true;
                            break;
                        case TypeSelector type when tag == 0: tag = IdentHash.Of(type.Name); break;
                        case IdSelector idSelector when id == 0: id = IdentHash.Of(idSelector.Id); break;
                        case ClassSelector classSelector: (classes ??= []).Add(IdentHash.Of(classSelector.Class)); break;
                    }
                }

                if (compound is CompoundSelector compoundSelector)
                {
                    for (var i = 0; i < compoundSelector.Length; i++)
                        Take(compoundSelector[i]);
                }
                else
                {
                    Take(compound);
                }

                var ends = EndsWithPseudoElement(compound);
                return skip
                    ? new SelectorStep(compound, combinator, 0, 0, null, ends)
                    : new SelectorStep(compound, combinator, tag, id, classes?.ToArray(), ends);
            }
        }

        /// <summary>What the cascade needs to know of a rule to let siblings share a style: whether its selector answers every sibling of the same tag and attributes alike, and which of its subjects add a box to an element.</summary>
        internal sealed class SharingFacts(bool stable, CompoundSelector[]? boxCreatingSubjects)
        {
            internal bool Stable { get; } = stable;

            internal CompoundSelector[]? BoxCreatingSubjects { get; } = boxCreatingSubjects;

            internal static SharingFacts Of(ISelector selector)
            {
                var subjects = new List<CompoundSelector>();
                SelectorSiblingStability.CollectBoxCreatingSubjects(selector, subjects);
                return new SharingFacts(SelectorSiblingStability.IsStable(selector), subjects.Count > 0 ? [.. subjects] : null);
            }
        }

        /// <summary>
        /// Whether no rule that could reach <paramref name="element"/> depends on anything about it but its parent, tag and attributes: its place among its siblings, what it contains, or a box
        /// or mark that matching it would add. Then a sibling with the same parent, tag and attributes is given the same style by the same rules, and the cascade can take the first one's.
        /// </summary>
        /// <remarks>
        /// The rules asked are the candidates the index offers for the element (whatever their media), a superset of the rules that match, which can only answer no where yes was possible.
        /// <paramref name="facts"/> keeps what was worked out of each rule, for the cascade that asks.
        /// </remarks>
        internal bool CanShareStyleAmongSiblings(PeachBrackets.Dom.Element element, Dictionary<ISelector, SharingFacts> facts, HtmlContainerInt? container)
        {
            var ruleSet = IndexedRuleSet;
            var idents = element.Idents;

            if (!AllShareable(ruleSet.UniversalRules, element, facts, container)) return false;
            if (ruleSet.TagRules.TryGetValue(idents.TagHash, out var tagRules) && !AllShareable(tagRules, element, facts, container)) return false;

            foreach (var classHash in idents.ClassHashes)
                if (ruleSet.ClassRules.TryGetValue(classHash, out var classRules) && !AllShareable(classRules, element, facts, container)) return false;

            if (idents.IdHash != 0 && ruleSet.IdRules.TryGetValue(idents.IdHash, out var idRules) && !AllShareable(idRules, element, facts, container)) return false;

            if (ruleSet.AttributeRules.Count > 0)
            {
                foreach (var nameHash in idents.AttributeNameHashes)
                    if (ruleSet.AttributeRules.TryGetValue(nameHash, out var attributeRules) && !AllShareable(attributeRules, element, facts, container)) return false;
            }

            return true;
        }

        // Whether the part of the alternative above its subject, reached through descendant and child combinators only, fails for the element's parent: then no sibling of the element is matched, whatever
        // the subject asks. (An alternative with a sibling combinator in front of the subject, or on a pseudo-element, is not decided here.)
        private static bool CannotMatchAnySibling(RuleData data, PeachBrackets.Dom.Element element)
        {
            var chain = data.Chain;
            if (data.Unmatchable) return true;
            if (data.LonePseudoClassRule || chain.Length < 2 || chain[0].EndsWithPseudoElement) return false;
            if (chain[1].Combinator is not (" " or ">" or null)) return false;

            return !MatchesChain(chain, element, subjectAssumed: true);
        }

        private static bool AllShareable(List<RuleData> bucket, PeachBrackets.Dom.Element element, Dictionary<ISelector, SharingFacts> facts, HtmlContainerInt? container)
        {
            foreach (var data in bucket)
            {
                var indexed = data.Indexed;
                if (indexed.EnclosingContainers is not null) return false;

                // A rule that applies to quirks mode alone is no rule at all in another mode, however unstable its selector is.
                if (indexed.QuirksOnly && container?.DocumentMode != DocumentMode.Quirks) continue;

                if (!facts.TryGetValue(data.Alternative, out var fact))
                    facts[data.Alternative] = fact = SharingFacts.Of(data.Alternative);

                if (!fact.Stable)
                {
                    // An alternative whose subject asks about its place or content still answers every sibling alike when what is above the subject (the same for all of them) does not match.
                    if (CannotMatchAnySibling(data, element)) continue;
                    return false;
                }

                // A document whose interaction state is live has one hovered element among identical siblings.
                if (indexed.Sharing.UsesInteractionState && container?.Interaction is not null) return false;

                if (fact.BoxCreatingSubjects is { } subjects)
                {
                    foreach (var subject in subjects)
                        if (SubjectWithoutPseudoElementMatches(subject, element)) return false;
                }
            }

            return true;
        }

        /// <summary>Whether the cascade finds rules through the indexed rule set (true) or the string-keyed index it replaced (false, kept as the oracle).</summary>
        internal static bool UseIndexedRuleSet { get; set; } = true;

        /// <summary>
        /// Runs both gathers for every box and throws when they find different rules. A hook for the test suite and for checking a corpus
        /// (set the environment variable <c>PEACHBRACKETS_VERIFY_RULESET</c> to <c>1</c>); too slow, and double-matching, for anything else.
        /// </summary>
        internal static bool VerifyIndexedRuleSet { get; set; } = Environment.GetEnvironmentVariable("PEACHBRACKETS_VERIFY_RULESET") == "1";

        [ThreadStatic] private static PseudoMatchSink? _spareSink;

        private List<IndexedRule> GatherMatchedRules(MediaQueryContext media, ICssDomNode node, bool? userAgentOnly, bool firstLineOnly, ContainerQuerySizes? containerSizes = null, string pseudoName = PseudoElementNames.FirstLine, int statefulMode = 0)
        {
            // Matching only says which pseudo-elements the element has (the names collect in the element's sink, in order); the element is given them once the rules are known,
            // so what matching reads is the element's own tree and not one it is adding to. A caller that only compares two matches (a restyle) sets a sink of its own.
            var element = node as PeachBrackets.Dom.Element;
            var ownElement = element is not null && element.PseudoMatch is null;
            if (ownElement)
            {
                // Most elements match no pseudo-element, so the sink is lent out and taken back rather than made for each.
                element!.PseudoMatch = _spareSink ?? new PseudoMatchSink();
                _spareSink = null;
            }

            try
            {
                var matched = GatherMatchedRulesOf(media, node, userAgentOnly, firstLineOnly, containerSizes, pseudoName, statefulMode);
                if (element?.PseudoMatch is { Names.Count: > 0 } elementSink)
                {
                    var names = elementSink.Names;
                    for (var n = 0; n < names.Count; n++)
                    {
                        var name = names[n];
                        if (n > 0 && names.IndexOf(name, 0, n) >= 0)
                            continue;

                        // A match that only compares leaves the element as it is.
                        if (elementSink.WouldCreate is { } probe)
                        {
                            if (elementSink.Box is { } owner && WouldCreatePseudoElementBox(owner, name))
                                probe.Add(name);
                        }
                        else
                        {
                            element.AddPseudoElement(name);
                        }
                    }

                    elementSink.Names.Clear();
                }

                return matched;
            }
            finally
            {
                if (ownElement)
                {
                    if (element!.PseudoMatch is { WouldCreate: null, Box: null } own && own.Names.Count == 0)
                        _spareSink = own;

                    element.PseudoMatch = null;
                }
            }
        }

        private List<IndexedRule> GatherMatchedRulesOf(MediaQueryContext media, ICssDomNode node, bool? userAgentOnly, bool firstLineOnly, ContainerQuerySizes? containerSizes, string pseudoName, int statefulMode)
        {
            if (!UseIndexedRuleSet)
                return GatherMatchedRulesLegacy(media, node, userAgentOnly, firstLineOnly, containerSizes, pseudoName, statefulMode);

            // A box in a shadow tree is matched by that tree's rules, which is what :host means in them (the string-keyed gather sets the same state).
            var savedShadow = ShadowStyleMatching.State;
            if (ShadowStyleMatching.TreeScopeOf(node) is { } treeScope)
                ShadowStyleMatching.State = new ShadowMatchState { RuleScope = treeScope };
            List<IndexedRule> indexed;
            try
            {
                indexed = GatherMatchedRulesIndexed(media, node, userAgentOnly, firstLineOnly, containerSizes, pseudoName, statefulMode);
            }
            finally
            {
                ShadowStyleMatching.State = savedShadow;
            }
            if (!VerifyIndexedRuleSet) return indexed;

            var legacy = GatherMatchedRulesLegacy(media, node, userAgentOnly, firstLineOnly, containerSizes, pseudoName, statefulMode);
            var expected = new HashSet<int>(legacy.Select(r => r.DocumentOrder));
            var actual = new HashSet<int>(indexed.Select(r => r.DocumentOrder));
            if (!expected.SetEquals(actual))
                throw new InvalidOperationException($"The indexed rule set and the string-keyed index disagree on <{node.TagName} id='{node.GetAttribute("id")}' class='{node.GetAttribute("class")}'>: legacy [{string.Join(",", expected.Order())}] vs indexed [{string.Join(",", actual.Order())}].");
            return indexed;
        }

        [ThreadStatic] private static List<uint>? _attributeHashScratch;

        /// <summary>
        /// <see cref="GatherMatchedRules"/> through the indexed rule set: the same rules (as a set), found through hashed buckets and matched
        /// through flat chains.
        /// </summary>
        internal List<IndexedRule> GatherMatchedRulesIndexed(MediaQueryContext media, ICssDomNode node, bool? userAgentOnly, bool firstLineOnly, ContainerQuerySizes? containerSizes = null, string pseudoName = PseudoElementNames.FirstLine, int statefulMode = 0)
        {
            var ruleSet = IndexedRuleSet;
            HashSet<IStyleRule>? seen = null;
            // Sized for about what the last element matched: growing a list from empty copies it at 4, 8, 16, 32 rules, and most elements match a dozen or more.
            var matched = new List<IndexedRule>(_matchedHint);

            void Collect(List<RuleData> bucket)
            {
                foreach (var data in bucket)
                {
                    var indexed = data.Indexed;
                    if (!PassesCandidateFilters(indexed, media, node, userAgentOnly, containerSizes, statefulMode)) continue;
                    var isMatch = firstLineOnly
                        ? MatchesAsPseudoSubject(indexed.Rule.Selector, node, pseudoName)
                        : data.Matches(node);
                    if (!isMatch) continue;

                    if (seen is null)
                    {
                        var duplicate = false;
                        foreach (var earlier in matched)
                        {
                            if (ReferenceEquals(earlier.Rule, indexed.Rule))
                            {
                                duplicate = true;
                                break;
                            }
                        }

                        if (duplicate) continue;

                        if (matched.Count >= 16)
                        {
                            seen = new HashSet<IStyleRule>(matched.Count * 2);
                            foreach (var earlier in matched) seen.Add(earlier.Rule);
                            seen.Add(indexed.Rule);
                        }
                    }
                    else if (!seen.Add(indexed.Rule))
                    {
                        continue;
                    }

                    matched.Add(indexed);
                }
            }

            Collect(ruleSet.UniversalRules);

            if (node.TagName is not null)
            {
                if (ruleSet.TagRules.TryGetValue(node.TagHash, out var tagRules)) Collect(tagRules);

                foreach (var classHash in node.ClassHashes)
                    if (ruleSet.ClassRules.TryGetValue(classHash, out var classRules)) Collect(classRules);

                var idHash = node.IdHash;
                if (idHash != 0 && ruleSet.IdRules.TryGetValue(idHash, out var idRules)) Collect(idRules);

                if (ruleSet.AttributeRules.Count > 0)
                {
                    var names = _attributeHashScratch;
                    _attributeHashScratch = null;
                    names ??= [];
                    names.Clear();
                    try
                    {
                        if (node.TryAddAttributeNameHashes(names))
                        {
                            foreach (var nameHash in names)
                                if (ruleSet.AttributeRules.TryGetValue(nameHash, out var attributeRules)) Collect(attributeRules);
                        }
                        else
                        {
                            // A node that cannot list its attributes might have any of them.
                            foreach (var attributeRules in ruleSet.AttributeRules.Values) Collect(attributeRules);
                        }
                    }
                    finally
                    {
                        names.Clear();
                        _attributeHashScratch = names;
                    }
                }
            }

            _matchedHint = Math.Clamp(matched.Count + 2, 4, 64);
            return matched;
        }

        [ThreadStatic] private static int _matchedHint;
    }
}
