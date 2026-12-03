using PeachBrackets.Css;
using PeachBrackets.Html.CounterStyles;
using PeachBrackets.Html.Entities;
using PeachBrackets.Html.Parse;
using PeachBrackets.Html.Utils;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace PeachBrackets.Html.Dom
{
    internal static class CssCounterEngine
    {
        public static CssCounter? GetCounter(CssBox box, string counterName)
        {
            InheritAndApplyCounter(box, counterName);
            return box.GetCounterOrNull(counterName);
        }

        /// <summary>
        /// Formats a resolved counter value as a string using the given CSS counter style
        /// (<c>decimal</c>, <c>decimal-leading-zero</c>, <c>lower-roman</c>, <c>upper-alpha</c>, etc.).
        /// This is the single counter-style resolver shared by <c>content: counter()</c>
        /// (<see cref="CssContentEngine"/>) and the list-item marker (<see cref="CssBoxMarker"/>).
        /// Per <see href="https://www.w3.org/TR/css-counter-styles-3/">CSS Counter Styles Level 3 §2</see>,
        /// an unknown or invalid style falls back to <c>decimal</c> rather than rendering nothing.
        /// </summary>
        public static string FormatCounterValue(int number, string style, CssBox? context) =>
            FormatCounterValue(number, style, context?.HtmlContainer?.CounterStyles);

        /// <summary>The same, for a caller that has the document's <c>@counter-style</c> registry but no box (a page margin box).</summary>
        public static string FormatCounterValue(int number, string style, CounterStyleRegistry? registry)
        {
            var custom = CounterStyleRegistry.Find(style, registry);

            return custom is not null
                ? CounterStyleFormatter.Format(number, custom, registry)
                : FormatCounterValue(number, style);
        }

        /// <summary>
        /// Formats with the predefined counter styles only; <see cref="FormatCounterValue(int, string, CssBox?)"/>
        /// is the document-aware entry point that also resolves <c>@counter-style</c> and <c>symbols()</c>.
        /// </summary>
        public static string FormatCounterValue(int number, string style)
        {
            if (style.Equals(Keywords.DecimalLeadingZero, StringComparison.OrdinalIgnoreCase))
            {
                return number.ToString("00", CultureInfo.InvariantCulture);
            }

            // "numeric" system (CSS Counter Styles Level 3 §6.1) - positional digit substitution, e.g.
            // arabic-indic, devanagari, thai, cjk-decimal.
            var positional = CommonUtils.ConvertToPositionalNumber(number, style);
            if (positional is not null)
            {
                return positional;
            }

            // "fixed" system (§6.4) - a finite, non-repeating symbol list; out of range falls through
            // to decimal below, same as every other unrepresentable case.
            var fixedSymbol = CommonUtils.ConvertToFixedCjkSymbol(number, style);
            if (fixedSymbol is not null)
            {
                return fixedSymbol;
            }

            // The longhand East Asian styles (section 7.1): additive over -9999..9999, cjk-decimal outside it.
            if (EastAsianCounterStyles.IsEastAsianCounterStyle(style))
            {
                return EastAsianCounterStyles.Format(number, style)
                    ?? CommonUtils.ConvertToPositionalNumber(number, Keywords.CjkDecimal)!;
            }

            if (style.Equals(Keywords.EthiopicNumeric, StringComparison.OrdinalIgnoreCase) && number >= 1)
            {
                return CommonUtils.ConvertToEthiopicNumber(number);
            }

            // "symbolic" system (§6.3) - a single fixed glyph, the same for every counter value (not
            // just every list item), unlike every style above/below. Handled here rather than only in
            // CssBoxMarker so content: counter(name, disclosure-open) agrees with the default marker.
            if (style.Equals(Keywords.DisclosureOpen, StringComparison.OrdinalIgnoreCase))
            {
                return "▾"; // U+25BE BLACK DOWN-POINTING SMALL TRIANGLE
            }

            if (style.Equals(Keywords.DisclosureClosed, StringComparison.OrdinalIgnoreCase))
            {
                return "▸"; // U+25B8 BLACK RIGHT-POINTING SMALL TRIANGLE
            }

            if (CommonUtils.IsAlphabeticCounterStyle(style))
            {
                var formatted = CommonUtils.ConvertToAlphaNumber(number, style);

                // Alphabetic/symbolic styles have no representation for values outside their range
                // (e.g. 0 or negatives, for which ConvertToAlphaNumber yields the empty string) - such
                // values fall back to decimal too, per CSS Counter Styles Level 3 §2.
                return formatted.Length > 0 ? formatted : number.ToString(CultureInfo.InvariantCulture);
            }

            // `decimal` (explicit) and any unknown/invalid style fall back to decimal.
            return number.ToString(CultureInfo.InvariantCulture);
        }

        private static void ApplyCounterResets(CssBox box)
        {
            foreach (var entry in CounterListGrammar.Parse(GetEffectiveCounterReset(box)))
            {
                // A bare reversed(name) with no explicit value starts one more than the count of
                // descendants in this scope that will increment the counter: each of the N contributors
                // applies its own -1 AFTER inheriting the reset value, so starting at N+1 makes the first
                // contributor land on N and the last on 1 - see MDN's counter-reset docs for
                // reversed(<counter-name>). A non-reversed bare name just uses the CSS-default initial
                // value of 0.
                var initialValue = entry.Value
                    ?? (entry.IsReversed ? ReversedInitialValue(box, entry.Name) : 0);

                var inherited = box.GetCounterOrNull(entry.Name);

                // CSS Lists 3 §4.4.1: a counter the box itself or one of its previous siblings created is replaced by the new one, not
                // nested inside it; only a counter from an ancestor (or an ancestor's earlier sibling) is nested in.
                var parentScopeCounter = inherited is { Creator: { } creator } && IsSelfOrPreviousSibling(creator, box)
                    ? inherited.ParentScope
                    : inherited;

                box.Counters[entry.Name] = new CssCounter(entry.Name, initialValue, entry.IsReversed, true, parentScopeCounter, ScopeParentOf(box, entry.Name), box, inherited);
            }
        }

        private static void ApplyCounterSets(CssBox box)
        {
            foreach (var entry in CounterListGrammar.Parse(GetEffectiveCounterSet(box)))
            {
                // counter-set's own per-property default when a name carries no explicit integer is 0.
                SetCounterValue(box, entry.Name, entry.Value ?? 0);
            }
        }

        private static void SetCounterValue(CssBox box, string counterName, int value)
        {
            var existing = box.GetCounterOrNull(counterName);
            box.Counters[counterName] = existing is not null
                ? existing with { Value = value }
                : new CssCounter(counterName, value, false, false, null, ScopeParentOf(box, counterName), box, IsImplicit: true);
        }

        private static bool IsSelfOrPreviousSibling(CssBox creator, CssBox box)
        {
            if (ReferenceEquals(creator, box)) return true;

            var parent = box.ParentBox;
            if (parent is null || !ReferenceEquals(creator.ParentBox, parent)) return false;

            var creatorIndex = parent.IndexOfChild(creator);
            return creatorIndex >= 0 && creatorIndex < parent.IndexOfChild(box);
        }

        /// <summary>
        /// <paramref name="structure"/> with each counter's value taken from the counter in <paramref name="source"/>'s chain that has the same
        /// creator (CSS Lists 3 §4.4.1 step 4: the values come from the element preceding in tree order, the set of counters from the parent
        /// and previous sibling). A counter with no match keeps its value.
        /// </summary>
        private static CssCounter WithValuesFrom(CssCounter structure, CssCounter source)
        {
            var parent = structure.ParentScope is null ? null : WithValuesFrom(structure.ParentScope, source);
            var value = structure.Value;

            if (structure.Creator is not null)
            {
                for (var candidate = source; candidate is not null; candidate = candidate.ParentScope)
                {
                    if (ReferenceEquals(candidate.Creator, structure.Creator))
                    {
                        value = candidate.Value;
                        break;
                    }
                }
            }

            return value == structure.Value && ReferenceEquals(parent, structure.ParentScope)
                ? structure
                : structure with { Value = value, ParentScope = parent };
        }

        private static void ApplyCounterIncrements(CssBox box)
        {
            Dictionary<string, int> incrementValues = [];

            foreach (var entry in CounterListGrammar.Parse(box.CounterIncrement))
            {
                // counter-increment's own per-property default when a name carries no explicit integer
                // is 1, which is what makes "counter-increment: a b" increment both by one.
                incrementValues[entry.Name] = entry.Value ?? 1;
            }

            // Per the CSS Lists spec, any box whose Display resolves to list-item automatically
            // increments the implicit "list-item" counter - equivalent to a UA-stylesheet rule
            // "display: list-item { counter-increment: list-item }" - regardless of what HTML tag
            // produced that Display value. This can't be expressed as a literal UA-stylesheet
            // selector (selectors can't match on a computed Display value), so it's applied here
            // directly. An author's own explicit counter-increment targeting list-item on the same
            // element still wins (already captured above, so it's not overwritten below).
            if (box.DerivedStyle.ActualDisplay == Keywords.ListItem && !incrementValues.ContainsKey(Keywords.ListItem))
            {
                var currentListItemCounter = box.GetCounterOrNull(Keywords.ListItem);
                incrementValues[Keywords.ListItem] = currentListItemCounter is { IsReversed: true } ? -1 : 1;
            }

            foreach (var incrementEntry in incrementValues)
            {
                if (box.TryGetCounter(incrementEntry.Key, out var counterValue))
                {
                    var targetValue = counterValue.Value + incrementEntry.Value;

                    var incrementedCounter = counterValue with
                    {
                        Value = targetValue
                    };

                    box.Counters[incrementEntry.Key] = incrementedCounter;
                }
                else
                {
                    var newCounter = new CssCounter(incrementEntry.Key, 1, false, true, null, ScopeParentOf(box, incrementEntry.Key), box, IsImplicit: true);
                    box.Counters[incrementEntry.Key] = newCounter;
                }
            }
        }

        /// <summary>
        /// Whether <paramref name="box"/> would contribute a <c>counter-increment</c> for
        /// <paramref name="counterName"/> - either explicitly declared, or (for "list-item" only)
        /// implicitly via a computed <c>Display: list-item</c>, mirroring the same default
        /// <see cref="ApplyCounterIncrements"/> applies. Shared so <see cref="CountScopeIncrements"/>
        /// (used to resolve a bare <c>reversed(name)</c> counter-reset's initial value) counts exactly
        /// the same set of contributors that will actually increment the counter later.
        /// </summary>
        private static bool WouldIncrementCounter(CssBox box, string counterName)
        {
            if (CounterNameAppears(box.CounterIncrement, counterName)) return true;
            return counterName == Keywords.ListItem && box.DerivedStyle.ActualDisplay == Keywords.ListItem;
        }

        private static bool CounterNameAppears(string counterPropertyValue, string counterName) =>
            CounterListGrammar.Mentions(counterPropertyValue, counterName);

        /// <summary>
        /// The initial value of a bare <c>reversed(name)</c> counter (css-lists-3 §4.4): the value the counter must start at so that the
        /// first element which sets it lands on the value it sets, and otherwise so that the last incrementing element lands on 1. In
        /// document order, every element in the scope adds its increment (the explicit <c>counter-increment</c> for the name, or the
        /// reversed default of -1 for a list item), and an element's own <c>counter-set</c> follows its increment, so the start is
        /// <c>set value - the sum so far</c>; when nothing sets it the last incrementing element lands on the negation of its own increment
        /// (1 for the default -1), so it is <c>-(last increment) - the whole sum</c>: the count of elements plus one when every increment is
        /// the default.
        /// </summary>
        private static int ReversedInitialValue(CssBox scopeBox, string counterName)
        {
            var sum = 0;
            var lastIncrement = -1;
            return ReversedInitialValueRecursive(scopeBox, counterName, ref sum, ref lastIncrement) ?? -lastIncrement - sum;
        }

        private static int? ReversedInitialValueRecursive(CssBox box, string counterName, ref int sum, ref int lastIncrement)
        {
            foreach (var child in box.Boxes)
            {
                if (WouldIncrementCounter(child, counterName))
                {
                    var explicitIncrement = CounterListGrammar.Parse(child.CounterIncrement).FirstOrDefault(e => e.Name == counterName);
                    lastIncrement = explicitIncrement.Name is not null ? explicitIncrement.Value ?? 1 : -1;
                    sum += lastIncrement;
                }

                var setEntry = CounterListGrammar.Parse(GetEffectiveCounterSet(child)).FirstOrDefault(e => e.Name == counterName);
                if (setEntry.Name is not null) return (setEntry.Value ?? 0) - sum;

                if (!CounterNameAppears(GetEffectiveCounterReset(child), counterName))
                {
                    var nested = ReversedInitialValueRecursive(child, counterName, ref sum, ref lastIncrement);
                    if (nested is not null) return nested;
                }
            }

            return null;
        }

        /// <summary>
        /// Counts descendants of <paramref name="scopeBox"/> that would increment
        /// <paramref name="counterName"/> within this counter's scope - used to resolve a bare
        /// <c>counter-reset: reversed(name)</c> (no explicit value)'s initial value, per MDN's
        /// documented behavior: the counter starts at the number of elements that will increment it,
        /// so the last one lands on 1 (assuming a +-1 increment magnitude). Does not descend into a
        /// nested descendant that establishes its own new scope for the same counter name (its own
        /// <c>counter-reset</c> mentions it) - that forms an independent inner counter.
        /// </summary>
        private static int CountScopeIncrements(CssBox scopeBox, string counterName)
        {
            var count = 0;
            CountScopeIncrementsRecursive(scopeBox, counterName, ref count);
            return count;
        }

        private static void CountScopeIncrementsRecursive(CssBox box, string counterName, ref int count)
        {
            foreach (var child in box.Boxes)
            {
                if (WouldIncrementCounter(child, counterName))
                {
                    count++;
                }

                var childCreatesNewScope = CounterNameAppears(GetEffectiveCounterReset(child), counterName);

                if (!childCreatesNewScope)
                {
                    CountScopeIncrementsRecursive(child, counterName, ref count);
                }
            }
        }

        /// <summary>
        /// Resolves <paramref name="box"/>'s effective <c>counter-reset</c> value, folding in the
        /// WHATWG HTML presentational hint for <c>&lt;ol start&gt;</c>/<c>&lt;ol reversed&gt;</c> (see
        /// https://html.spec.whatwg.org/multipage/rendering.html#the-ol-element-2) when the cascaded
        /// value is still exactly the bare UA default ("list-item", set in CssDefaults.cs for
        /// ol/ul/menu/dir) - i.e. no author CSS has actually overridden counter-reset on this element,
        /// matching real presentational-hint precedence (lowest priority; any literal author/UA CSS
        /// declaration - even one only targeting a different, unrelated counter name - wins outright).
        /// </summary>
        private static string GetEffectiveCounterReset(CssBox box)
        {
            var counterReset = EffectiveCounterResetHints(box);

            // Style containment (css-contain-2 §3.3): the box behaves as if it had a counter-reset for every counter its subtree increments or sets, so that
            // what happens to them in there is scoped to the subtree.
            if (DomUtils.AppliesStyleContainment(box))
            {
                var touched = new HashSet<string>(StringComparer.Ordinal);
                CollectTouchedCounters(box, touched);

                foreach (var name in touched)
                {
                    if (!CounterNameAppears(counterReset, name))
                        counterReset = counterReset is Keywords.None ? name : counterReset + " " + name;
                }
            }

            return counterReset;
        }

        private static string EffectiveCounterResetHints(CssBox box)
        {
            var counterReset = box.CounterReset;

            if (box.HtmlTag is not null &&
                box.HtmlTag.Name.Equals("ol", StringComparison.OrdinalIgnoreCase) &&
                counterReset.Trim().Equals(Keywords.ListItem, StringComparison.OrdinalIgnoreCase))
            {
                var hasStart = int.TryParse(box.GetAttribute("start"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var startValue);
                // "reversed" is an HTML boolean attribute - its mere presence means true, regardless
                // of value. A bare `<ol reversed>` (the common form) parses with a null attribute
                // value, not an empty string, so a truthiness check on GetAttribute's return value
                // would incorrectly treat it as absent; existence is what matters here.
                var isReversed = box.HtmlTag.HasAttribute("reversed");

                if (isReversed)
                {
                    return hasStart
                        ? $"reversed({Keywords.ListItem}) {startValue + 1}"
                        : $"reversed({Keywords.ListItem})";
                }

                if (hasStart)
                {
                    return $"{Keywords.ListItem} {startValue - 1}";
                }
            }

            return counterReset;
        }

        /// <summary>
        /// Resolves <paramref name="box"/>'s effective <c>counter-set</c> value, folding in the WHATWG
        /// HTML presentational hint for <c>&lt;li value&gt;</c> when the cascaded value is still the
        /// untouched initial value ("none" - no UA/author CSS sets counter-set for lists at all today).
        /// </summary>
        private static string GetEffectiveCounterSet(CssBox box)
        {
            var counterSet = box.CounterSet;

            if (box.HtmlTag is not null &&
                box.HtmlTag.Name.Equals("li", StringComparison.OrdinalIgnoreCase) &&
                counterSet is Keywords.None &&
                int.TryParse(box.GetAttribute("value"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
            {
                return $"{Keywords.ListItem} {value}";
            }

            return counterSet;
        }

        private static void InheritAndApplyCounter(CssBox? currentBox, string counterName)
        {
            if (currentBox is null)
            {
                return;
            }

            // A box can be reached by more than one independent resolution chain - its own top-down
            // ancestor walk, and also as the "last child in scope" a later sibling resolves through
            // when looking up its own inheritance. Only the first visit should actually apply this
            // box's own reset/increment/set contribution; a later revisit must leave the
            // already-finalized value alone (see FinalizedCounterNames's own doc comment).
            if (!currentBox.FinalizedCounterNames.Add(counterName))
            {
                return;
            }

            var hasNewScope = false;

            if (currentBox.TryGetCounter(counterName, out var currentBoxValue))
            {
                hasNewScope = currentBoxValue.IsNewScope;
            }

            if (!hasNewScope)
            {
                var parentBox = currentBox.ParentBox;

                InheritAndApplyCounter(parentBox, counterName);

                // CSS Lists 3 §4.4.1: the set of counters is the parent's, plus the previous sibling's own counters for a name the parent
                // does not have; their values come from the element preceding this one in tree order (the sibling's last descendant in
                // scope, or the parent), matched by the counter's creator. A counter created inside the sibling's subtree is not the
                // sibling's own counter, so it does not leak out to this element.
                CssCounter? inherited = null;

                if (parentBox is not null && parentBox.TryGetCounter(counterName, out var parentCounterValue)
                    && IsInScope(currentBox, parentCounterValue))
                {
                    inherited = parentCounterValue with { IsNewScope = false };
                }

                var previousSibling = GetPreviousSibling(currentBox);

                if (previousSibling is not null)
                {
                    var lastChildInScope = GetLastChildInScope(previousSibling, counterName);

                    InheritAndApplyCounter(previousSibling, counterName);
                    InheritAndApplyCounter(lastChildInScope, counterName);

                    if (inherited is null
                        && TryGetOutgoingCounter(previousSibling, counterName, out var siblingCounter)
                        && IsInScope(currentBox, siblingCounter))
                    {
                        inherited = siblingCounter with { IsNewScope = false };
                    }

                    if (TryGetOutgoingCounter(lastChildInScope, counterName, out var sourceCounter)
                        && IsInScope(currentBox, sourceCounter))
                    {
                        // A counter only incremented or set, never reset, stays in scope past the wrapper it was first used in.
                        inherited = inherited is null
                            ? sourceCounter is { IsImplicit: true } ? sourceCounter with { IsNewScope = false } : null
                            : WithValuesFrom(inherited, sourceCounter);
                    }
                }

                if (inherited is not null)
                {
                    currentBox.Counters[counterName] = inherited;
                }
            }

            ApplyCounterResets(currentBox);
            ApplyCounterIncrements(currentBox);
            ApplyCounterSets(currentBox);

        }

        /// <summary>
        /// The element a <c>list-item</c> counter created by <paramref name="box"/> is confined to, when the
        /// box tree cannot say so itself: the innermost <c>display: contents</c> element <paramref name="box"/>
        /// was lifted out of, which is its element parent (CSS Display 3 §2.5 removes only that element's own
        /// box, so its children stay its children in the element tree, which is what CSS Lists 3 §4.4.1
        /// scopes a counter by). Null for a box no such element lifted - the box tree is the element tree
        /// there - and for every counter but <c>list-item</c>.
        /// </summary>
        /// <remarks>
        /// Only <c>list-item</c>, deliberately. Browsers number the items of a list by the list element that
        /// owns them, contents or not, so the items of a second list start again at 1; but a counter an author
        /// increments without ever resetting it leaks past the element it was first incremented in - through a
        /// plain wrapper as much as through a <c>display: contents</c> one (Chrome and this engine's ordinary
        /// inheritance agree). Scoping those strictly for a lifted box alone would make a contents wrapper
        /// number differently from the same markup with a plain <c>div</c>, which is exactly what
        /// <c>display: contents</c> must not do.
        /// </remarks>
        private static CssBox? ScopeParentOf(CssBox box, string counterName) =>
            counterName == Keywords.ListItem && box.DisplayContentsAncestors is { Count: > 0 } shells ? shells[^1] : null;

        /// <summary>
        /// Whether <paramref name="counter"/> is still in scope at <paramref name="box"/>. Only a counter
        /// with a recorded <see cref="CssCounter.ScopeParent"/> can be out of scope: a lifted item's counter
        /// is carried by the flattened box tree to whatever follows the list (a paragraph, and through it
        /// the next list), which the element tree keeps out of it, so <c>c</c> in
        /// <c>&lt;ol style="display:contents"&gt;&lt;li&gt;a&lt;li&gt;b&lt;/ol&gt;&lt;p&gt;x&lt;/p&gt;&lt;ol
        /// style="display:contents"&gt;&lt;li&gt;c&lt;/li&gt;&lt;/ol&gt;</c> numbered 3 rather than 1.
        /// </summary>
        private static bool IsInScope(CssBox box, CssCounter counter) =>
            counter.ScopeParent is null || IsAnonymous(box) || IsElementDescendantOf(box, counter.ScopeParent);

        /// <summary>
        /// A box no element produced: the wrapper the parser puts around an inline run, a bare-text box. It
        /// has no place in the element tree to be in or out of scope, and it is made after
        /// <c>display: contents</c> boxes are lifted, so it carries no record of the list it sits in - judging
        /// it by its box parent would drop the counter of a list item that has bare text after it, and the
        /// next item would restart at 1. It only passes the counter on; the element that asks for it decides.
        /// </summary>
        private static bool IsAnonymous(CssBox box) => box.HtmlTag is null && !box.IsPseudoElement;

        private static bool IsElementDescendantOf(CssBox box, CssBox ancestor)
        {
            // A lifted box's element parent is its innermost shell, not its box parent; a shell itself keeps
            // the box parent it had (CssBox.DisplayContents.cs), which is its element parent too.
            for (var current = box; current is not null;
                 current = current.DisplayContentsAncestors is { Count: > 0 } shells ? shells[^1] : current.ParentBox)
            {
                if (ReferenceEquals(current, ancestor)) return true;
            }

            return false;
        }

        private static CssBox? GetPreviousSibling(CssBox b)
        {
            if (b.ParentBox == null) return null;

            var index = b.ParentBox.IndexOfChild(b);
            if (index <= 0) return null;
            var diff = 1;
            var sib = b.ParentBox.Boxes[index - diff];

            // A captioned table's grid decoration box (CssBox.TableGridDecorationBox, issue #721) is a
            // synthetic paint-only Boxes[0] with no counters of its own to inherit or increment - stepped
            // over exactly like DomUtils.GetPreviousSibling steps over it, so the caption's own counter
            // resolution sees whatever preceded the table itself.
            while ((sib.DerivedStyle.ActualDisplay == Keywords.None || sib.IsTableGridDecorationBox) && index - diff - 1 >= 0)
            {
                sib = b.ParentBox.Boxes[index - ++diff];
            }

            sib = sib.DerivedStyle.ActualDisplay == Keywords.None || sib.IsTableGridDecorationBox ? null : sib;

            return sib;
        }

        /// <summary>
        /// Whether style containment (css-contain-2 §3.3) keeps what <paramref name="box"/>'s subtree does to the counter <paramref name="counterName"/> inside
        /// it: it applies to the box and the subtree increments or sets that counter, or has a list item (which increments <c>list-item</c>).
        /// </summary>
        private static bool IsolatesCounter(CssBox box, string counterName)
        {
            if (!DomUtils.AppliesStyleContainment(box)) return false;

            var touched = new HashSet<string>(StringComparer.Ordinal);
            CollectTouchedCounters(box, touched);

            return touched.Contains(counterName);
        }

        /// <summary>The names of the counters <paramref name="box"/> and everything under it increments or sets.</summary>
        private static void CollectTouchedCounters(CssBox box, HashSet<string> names)
        {
            if (box.DerivedStyle.ActualDisplay == Keywords.None) return;

            foreach (var entry in CounterListGrammar.Parse(box.CounterIncrement)) names.Add(entry.Name);
            foreach (var entry in CounterListGrammar.Parse(GetEffectiveCounterSet(box))) names.Add(entry.Name);
            if (box.DerivedStyle.ActualDisplay == Keywords.ListItem) names.Add(Keywords.ListItem);

            foreach (var child in box.Boxes)
                CollectTouchedCounters(child, names);
        }

        /// <summary>
        /// The counter that follows <paramref name="box"/> into what comes after it: its own, or for a box that style containment isolates the counter, the one it
        /// had before it reset the counter for its subtree - what happened in there is not seen outside.
        /// </summary>
        private static bool TryGetOutgoingCounter(CssBox box, string counterName, out CssCounter counter)
        {
            if (IsolatesCounter(box, counterName))
            {
                if (box.TryGetCounter(counterName, out var inner) && inner.Shadowed is { } outer)
                {
                    counter = outer;
                    return true;
                }

                counter = null!;
                return false;
            }

            return box.TryGetCounter(counterName, out counter!);
        }

        private static CssBox GetLastChildInScope(CssBox box, string counterName)
        {
            while (true)
            {
                // A box that isolates the counter is where the walk stops: what is under it is not seen from outside.
                if (box.Boxes.Count == 0 || IsolatesCounter(box, counterName))
                {
                    return box;
                }

                var lastChild = box;

                foreach (var childBox in box.Boxes)
                {
                    // A box with display: none generates nothing, so it does not take part in counting (CSS Lists 3 §4.3), as GetPreviousSibling already has it.
                    if (childBox.DerivedStyle.ActualDisplay == Keywords.None || childBox.IsTableGridDecorationBox) continue;

                    if (childBox.TryGetCounter(counterName, out var counter))
                    {
                        if (counter.IsNewScope)
                        {
                            continue;
                        }
                    }

                    lastChild = childBox;
                }

                // Every child was skipped (display: none, or a scope of its own): the box itself is the last one in scope.
                if (ReferenceEquals(lastChild, box)) return box;

                box = lastChild;
            }
        }
    }
}
