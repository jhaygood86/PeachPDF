using PeachBrackets.Css;
using PeachDrawing.Core;
using PeachBrackets.Html.Utils;
using System;
using System.Collections.Generic;

namespace PeachBrackets.Html.Dom
{
    internal abstract partial class StyleCarrier
    {

        /// <summary>
        /// The <c>&lt;custom-ident&gt;</c> argument of <c>position: running(&lt;custom-ident&gt;)</c>
        /// (css-gcpm-3), or null when <see cref="CssBox.IsRunningPositioned"/> is false. A PeachPDF-internal
        /// companion to <see cref="Position"/> with no <c>css-properties.json</c> propertyPath of its
        /// own - see <c>DisplayPositioningArea</c> in <c>ComputedStyleAreas.cs</c>.
        /// </summary>
        public string? RunningElementName
        {
            get => _computedStyle.DisplayPositioning.RunningElementName;
            set
            {
                var area = _computedStyle.DisplayPositioning;
                var newArea = area.SetPropertyValueShared(Transitions, area.RunningElementName, value, static (a, v) => a with { RunningElementName = v });
                _computedStyle = _computedStyle.AdoptAreaShared(Transitions, area, newArea, static (s, a) => s with { DisplayPositioning = a });
            }
        }


        /// <summary>
        /// The <c>left</c>/<c>right</c> half of css-text-decor-4 §2.5's compound
        /// <c>text-underline-position</c> grammar (issue #1146) - a PeachPDF-internal companion to
        /// <see cref="TextUnderlinePosition"/> with no <c>css-properties.json</c> propertyPath of its
        /// own, set together with it by that same property's <c>customSetter</c>
        /// (<see cref="TextUnderlinePositionGrammar"/>). Meaningful only under a true vertical writing
        /// mode - see <c>FragmentPainter.Decorations.cs</c>'s <c>ResolveUnderlineCross</c>; inert under
        /// <c>horizontal-tb</c>.
        /// </summary>
        public CssProperty<TextUnderlineSide> TextUnderlineSide
        {
            get => _computedStyle.Text.TextUnderlineSide;
            set
            {
                var area = _computedStyle.Text;
                var newArea = area.SetPropertyValueShared(Transitions, area.TextUnderlineSide, value, static (a, v) => a with { TextUnderlineSide = v });
                _computedStyle = _computedStyle.AdoptAreaShared(Transitions, area, newArea, static (s, a) => s with { Text = a });
            }
        }


        /// <summary>
        /// The full, unresolved <c>font-family</c> list as authored (e.g. <c>"Latin", "Symbols", serif</c>),
        /// as opposed to <see cref="FontFamily"/> which the cascade already collapses to the first family
        /// that exists. Retained so per-codepoint font matching can walk the whole stack. Inherited alongside <see cref="FontFamily"/>.
        /// </summary>
        public string? FontFamilyList
        {
            get => _computedStyle.Font.FontFamilyList;
            set
            {
                var area = _computedStyle.Font;
                var newArea = area.SetPropertyValueShared(Transitions, area.FontFamilyList, value, static (a, v) => a with { FontFamilyList = v });
                _computedStyle = _computedStyle.AdoptAreaShared(Transitions, area, newArea, static (s, a) => s with { Font = a });
            }
        }

    }
}
