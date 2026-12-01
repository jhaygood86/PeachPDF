using PeachBrackets.Html.Dom;
using PeachBrackets.Html.Utils;
using System.Collections.Generic;
using System.Linq;
using DomElement = PeachBrackets.Dom.Element;
using DomPseudoElement = PeachBrackets.Dom.PseudoElement;

namespace PeachBrackets.Html.Parse
{
    // The pseudo-elements of the elements: virtual children of their originating element, whose style is made here on a StyleBuilder as the element's own is (see PeachBrackets.Dom.PseudoElement).
    internal sealed partial class ElementCascade
    {
        private readonly Dictionary<DomPseudoElement, (Dictionary<string, string?> Properties, Dictionary<string, string>? Custom)> _pseudoStepNine = [];
        private readonly Dictionary<DomPseudoElement, (bool LineHeight, bool FontSize, bool MathDepth)> _pseudoDeclared = [];

        /// <summary>Which of the properties the cascade settles after the declarations a declaration of the pseudo-element itself set, as step 9 left them (see <see cref="DeclaredOf"/>).</summary>
        internal (bool LineHeight, bool FontSize, bool MathDepth) DeclaredOfPseudo(DomPseudoElement pseudo) => _pseudoDeclared[pseudo];

        /// <summary>
        /// The style the pseudo-element <paramref name="name"/> of <paramref name="element"/> computes to, made on first ask on a builder that inherits from <paramref name="inheritFrom"/> (the element's
        /// own builder when null): the rules whose subject names the pseudo-element and whose rest matches the element, through the same <c>StartStyle</c> and <c>ApplyDeclarations</c> an element's style is
        /// made by. The element's own style is made first. The result is on the pseudo-element (<see cref="DomPseudoElement.CascadedStyle"/>), which the element keeps in
        /// <see cref="DomElement.PseudoElements"/>; the pseudo-element is made if the element's match did not name it.
        /// </summary>
        internal StyleBuilder StyleOfPseudo(DomElement element, string name, StyleBuilder? inheritFrom = null)
        {
            var owner = StyleOf(element);
            var pseudo = element.AddPseudoElement(name);
            if (pseudo.Builder is { } known && _pseudoDeclared.ContainsKey(pseudo))
                return known;

            var builder = new StyleBuilder(_container, inheritFrom ?? owner, pseudo, null, !element.IsHtmlElement);
            DomParser.StartStyle(_valueParser, builder);

            var scope = ShadowStyleMatching.TreeScopeOf(pseudo);
            var data = scope?.StyleData ?? _documentData;
            var uaRules = data.GetUserAgentStyleRules(_media, pseudo, _sizes);
            var (authorNormal, authorImportant) = data.GetAuthorStyleRulesForCascade(_media, pseudo, _sizes);

            DomParser.ApplyDeclarations(_valueParser, builder, data, uaRules, authorNormal, authorImportant, new PendingVarMap());

            pseudo.CascadedStyle = builder.ComputedStyle;
            pseudo.Builder = builder;
            _pseudoDeclared[pseudo] = (builder.LineHeightDeclared, builder.FontSizeDeclared, builder.MathDepthDeclared);
            _pseudoStepNine[pseudo] = RecordSnapshots ? (CssUtils.SnapshotProperties(builder), CssUtils.SnapshotCustomProperties(builder)) : ([], null);

            // What a child of the pseudo-element inherits (none has one, but a nested pseudo-element's style would).
            DomParser.FinishInheritedStyle(_valueParser, builder);
            return builder;
        }

        /// <summary>
        /// Makes the style of every pseudo-element the box cascade made a box for (and kept the style of, <see cref="DomElement.PseudoCascadedStyles"/>) and says where it differs from the one the box
        /// cascade gave it. Each difference is one line.
        /// </summary>
        private void VerifyPseudoElements(DomElement element, List<string> differences, ref int compared)
        {
            if (element.PseudoCascadedStyles is not { Count: > 0 } onBoxes)
                return;

            foreach (var (name, style) in onBoxes)
            {
                var builder = StyleOfPseudo(element, name, InheritFromOf(element, name));
                var pseudo = element.PseudoElementNamed(name)!;
                var (properties, custom) = _pseudoStepNine[pseudo];

                var carrier = new StyleBuilder(_container, null, element, null, false);
                carrier.AdoptComputedStyle(style);
                var expected = CssUtils.SnapshotProperties(carrier);
                var expectedCustom = CssUtils.SnapshotCustomProperties(carrier);

                var differing = expected.Where(entry => !IsLogical(entry.Key) && (!properties.TryGetValue(entry.Key, out var other) || other != entry.Value))
                    .Select(entry => $"{entry.Key}: box '{entry.Value}' pseudo '{(properties.TryGetValue(entry.Key, out var v) ? v : null)}'").ToList();
                if ((expectedCustom?.Count ?? 0) != (custom?.Count ?? 0) || (expectedCustom is not null && expectedCustom.Any(entry => custom is null || !custom.TryGetValue(entry.Key, out var other) || other != entry.Value)))
                    differing.Add("custom properties");

                compared++;
                if (differing.Count > 0)
                    differences.Add($"<{element.LocalName}{(element.Id.Length > 0 ? "#" + element.Id : string.Empty)}>::{name}: {string.Join("; ", differing.Take(6))}");
            }
        }

        // Which builder a pseudo-element inherits from: its element's, except where the pseudo-element is not a child of it in the box tree.
        private StyleBuilder? InheritFromOf(DomElement element, string name) =>
            element.PseudoInheritFrom is { } from && from.TryGetValue(name, out var parent) ? StyleOf(parent) : null;
    }
}
