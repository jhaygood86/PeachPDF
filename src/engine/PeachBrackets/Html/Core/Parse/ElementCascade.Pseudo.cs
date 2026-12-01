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

            return MakePseudoStyle(element, pseudo, inheritFrom ?? owner);
        }

        /// <summary>
        /// The style the pseudo-element <paramref name="name"/> of the pseudo-element <paramref name="via"/> computes to (the <c>::marker</c> of a <c>::before</c> that is a list item), which inherits from
        /// the style of the pseudo-element it hangs on, made first.
        /// </summary>
        internal StyleBuilder StyleOfNestedPseudo(DomPseudoElement via, string name)
        {
            var parent = StyleOfPseudo(via.Originating, via.Name);
            var pseudo = via.AddNested(name);
            if (pseudo.Builder is { } known && _pseudoDeclared.ContainsKey(pseudo))
                return known;

            return MakePseudoStyle(via.Originating, pseudo, parent);
        }

        private StyleBuilder MakePseudoStyle(DomElement element, DomPseudoElement pseudo, StyleBuilder inheritFrom)
        {
            var builder = new StyleBuilder(_container, inheritFrom, pseudo, null, !element.IsHtmlElement);
            DomParser.StartStyle(_valueParser, builder);

            var scope = ShadowStyleMatching.TreeScopeOf(pseudo);
            var data = scope?.StyleData ?? _documentData;
            var uaRules = data.GetUserAgentStyleRules(_media, pseudo, _sizes);
            var (authorNormal, authorImportant) = data.GetAuthorStyleRulesForCascade(_media, pseudo, _sizes);

            DomParser.ApplyDeclarations(_valueParser, builder, data, uaRules, authorNormal, authorImportant, new PendingVarMap());

            pseudo.CascadedStyle = builder.ComputedStyle;
            pseudo.Builder = builder;
            _pseudoDeclared[pseudo] = (builder.LineHeightDeclared, builder.FontSizeDeclared, builder.MathDepthDeclared);

            // What a child of the pseudo-element inherits (none has one, but a nested pseudo-element's style would).
            DomParser.FinishInheritedStyle(_valueParser, builder);
            return builder;
        }

        /// <summary>
        /// The style of a pseudo-element that has no box of its own (<c>::first-line</c>, <c>::selection</c>, <c>::highlight()</c>): the declarations of the rules that name it for the element, applied over
        /// the element's own style (the rules of such a pseudo-element are found by <c>CssData.GetFirstLineStyleRules</c>, which does not test the ancestors of a complex selector). Null when no rule does.
        /// </summary>
        /// <param name="element">the originating element</param>
        /// <param name="name">the pseudo-element's name as a selector says it</param>
        /// <param name="seedVerticalAlign">whether it starts with the element's own <c>vertical-align</c> (a first line's layout compares them), which is not inherited</param>
        /// <param name="documentSheets">whether the document's own style sheets are the ones that are read, whatever tree the element is in</param>
        internal StyleBuilder? StyleOfPseudoSubject(DomElement element, string name, bool seedVerticalAlign, bool documentSheets)
        {
            var owner = StyleOf(element);
            var pseudo = element.AddPseudoElement(name);
            if (_pseudoDeclared.ContainsKey(pseudo))
                return pseudo.Builder;

            _pseudoDeclared[pseudo] = default;

            var data = documentSheets ? _documentData : ShadowStyleMatching.TreeScopeOf(element)?.StyleData ?? _documentData;
            var firstLine = name == PeachBrackets.Css.PseudoElementNames.FirstLine;
            var uaRules = (firstLine ? data.GetFirstLineStyleRules(_media, element, userAgentOnly: true, _sizes) : data.GetSelectionStyleRules(_media, element, userAgentOnly: true, name, _sizes)).ToList();
            var authorRules = (firstLine ? data.GetFirstLineStyleRules(_media, element, userAgentOnly: false, _sizes) : data.GetSelectionStyleRules(_media, element, userAgentOnly: false, name, _sizes)).ToList();
            if (uaRules.Count == 0 && authorRules.Count == 0)
                return null;

            var builder = new StyleBuilder(_container, owner, pseudo, null, !element.IsHtmlElement);
            builder.InheritStyle();
            if (seedVerticalAlign)
                builder.VerticalAlign = owner.VerticalAlign;

            DomParser.ApplyPseudoSubjectDeclarations(_valueParser, builder, uaRules, authorRules);
            pseudo.CascadedStyle = builder.ComputedStyle;
            pseudo.Builder = builder;
            return builder;
        }
    }
}
