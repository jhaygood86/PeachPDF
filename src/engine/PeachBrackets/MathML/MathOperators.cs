#region PeachPDF - A .NET library for rendering HTML to PDF
//
// What MathML Core says about operators, over the presentation tree: which node is an embellished operator and which <mo> is its core, the
// form of that operator from where the embellished operator sits, and the properties (spacing, stretching, large operator) its dictionary entry
// and attributes give it. MathLayoutEngine asks this for every row it assembles.
//
#endregion

using System;
using System.Collections.Generic;
using System.Linq;

namespace PeachBrackets.MathML
{
    /// <summary>The size a stretchy operator is asked to cover along the block axis: the ink ascent and descent of the other children of its row.</summary>
    internal readonly record struct StretchConstraint(double Ascent, double Descent, double? Inline = null);

    // (Inline is set when the operator is asked to cover a width along the inline axis, which is the only thing then asked of it.)

    /// <summary>An operator's properties once its attributes and dictionary entry are resolved (MathML Core 3.2.4.2).</summary>
    internal readonly record struct OperatorProperties(
        MathTokenNode Core, string Form, MathLength LSpace, MathLength RSpace, bool Stretchy, bool Symmetric, bool LargeOp, bool MovableLimits,
        MathLength? MinSize, MathLength? MaxSize, bool InlineAxis, MathLength DictionaryLSpace, MathLength DictionaryRSpace);

    internal static class MathOperators
    {
        /// <summary>Sets <see cref="MathNode.Parent"/> all the way down from <paramref name="root"/>.</summary>
        public static void AssignParents(MathNode root)
        {
            foreach (var child in InFlowChildren(root))
            {
                child.Parent = root;
                AssignParents(child);
            }
        }

        /// <summary>The children of a node in document order.</summary>
        public static IEnumerable<MathNode> InFlowChildren(MathNode node)
        {
            switch (node)
            {
                case MathRowNode row:
                    return row.Children;
                case MathFractionNode frac:
                    return [frac.Numerator, frac.Denominator];
                case MathRadicalNode rad:
                    return rad.Index is { } index ? [rad.Radicand, index] : [rad.Radicand];
                case MathScriptNode script:
                    return new[] { script.Base, script.Sub, script.Sup }.Where(n => n is not null)!;
                case MathUnderOverNode uo:
                    return new[] { uo.Base, uo.Under, uo.Over }.Where(n => n is not null)!;
                case MathMultiscriptsNode ms:
                    return new[] { ms.Base }.Concat(ms.PostScripts.SelectMany(p => new[] { p.Sub, p.Sup })).Concat(ms.PreScripts.SelectMany(p => new[] { p.Sub, p.Sup })).Where(n => n is not null)!;
                case MathTableNode table:
                    return table.Rows.SelectMany(r => r.Label is { } label ? r.Cells.Prepend(label) : r.Cells);
                case MathTableRowNode row:
                    return row.Label is { } l ? row.Cells.Prepend(l) : row.Cells;
                case MathTableCellNode cell:
                    return [cell.Content];
                case MathPhantomNode phantom:
                    return [phantom.Content];
                case MathPaddedNode padded:
                    return [padded.Content];
                case MathEncloseNode enclose:
                    return [enclose.Content];
                case MathErrorNode error:
                    return [error.Content];
                default:
                    return [];
            }
        }

        /// <summary>MathML Core 3.2.5.1: <c>mtext</c> and <c>mspace</c> are space-like, and so is a grouping element or <c>mpadded</c> whose children all are.</summary>
        public static bool IsSpaceLike(MathNode node) => node switch
        {
            MathSpaceNode => true,
            MathTokenNode { Kind: MathTokenKind.Text } => true,
            MathRowNode row => row.Children.All(IsSpaceLike),
            MathPaddedNode padded => IsSpaceLike(padded.Content),
            MathErrorNode error => IsSpaceLike(error.Content),
            MathPhantomNode phantom => IsSpaceLike(phantom.Content),
            MathEncloseNode enclose => IsSpaceLike(enclose.Content),
            _ => false,
        };

        /// <summary>
        /// The core operator when <paramref name="node"/> is an embellished operator (MathML Core 3.2.4.1): an <c>mo</c>, a scripted element or fraction whose
        /// first child is one, or a grouping element or <c>mpadded</c> with exactly one, whatever else it holds being space-like. Null otherwise.
        /// </summary>
        public static MathTokenNode? CoreOperator(MathNode node)
        {
            switch (node)
            {
                case MathTokenNode { Kind: MathTokenKind.Operator } token:
                    return token;
                case MathScriptNode script:
                    return CoreOperator(script.Base);
                case MathUnderOverNode uo:
                    return CoreOperator(uo.Base);
                case MathMultiscriptsNode ms:
                    return CoreOperator(ms.Base);
                case MathFractionNode frac:
                    return CoreOperator(frac.Numerator);
                case MathRowNode { EmbellishedByFirstChild: true } byFirst:
                    return byFirst.Children.Count > 0 ? CoreOperator(byFirst.Children[0]) : null;
                case MathRowNode row:
                    return SoleNotSpaceLike(row.Children) is { } only ? CoreOperator(only) : null;
                case MathPaddedNode padded:
                    return CoreOperator(padded.Content);
                case MathPhantomNode phantom:
                    return CoreOperator(phantom.Content);
                case MathErrorNode error:
                    return CoreOperator(error.Content);
                default:
                    return null;
            }
        }

        static MathNode? SoleNotSpaceLike(IReadOnlyList<MathNode> children)
        {
            MathNode? found = null;
            foreach (var child in children)
            {
                if (IsSpaceLike(child)) continue;
                if (found is not null) return null;
                found = child;
            }

            return found;
        }

        /// <summary>The child through which <paramref name="embellished"/> is an embellished operator: the one that carries the core.</summary>
        public static MathNode? EmbellishingChild(MathNode embellished) => embellished switch
        {
            MathScriptNode script => script.Base,
            MathUnderOverNode uo => uo.Base,
            MathMultiscriptsNode ms => ms.Base,
            MathFractionNode frac => frac.Numerator,
            MathRowNode { EmbellishedByFirstChild: true } byFirst => byFirst.Children.Count > 0 ? byFirst.Children[0] : null,
            MathRowNode row => SoleNotSpaceLike(row.Children),
            MathPaddedNode padded => padded.Content,
            MathPhantomNode phantom => phantom.Content,
            MathErrorNode error => error.Content,
            _ => null,
        };

        /// <summary>
        /// Whether an operator's text is one of the accents of MathML 3's operator dictionary (the diaeresis, macron, acute, caron, breve, dot, ring, tilde and the
        /// combining marks). Core's dictionary carries no accent property, so an element that does not say is not decided by it there; a browser that follows
        /// MathML 3 here (WebKit) sets an accent over a short base at the accent base height.
        /// </summary>
        public static bool IsAccentCharacter(string text)
        {
            if (text.Length != 1)
                return false;

            var c = text[0];
            return c is '¨' or '¯' or '´' or '¸' or 'ˆ' or 'ˇ' or 'ˉ' or 'ˊ' or 'ˋ' or 'ˍ' or '˘' or '˙'
                or '˚' or '˜' or '˝' or '˷' or '‾' or '⃛' or '⃜'
                || c is >= '̀' and <= 'ͯ';
        }

        static bool IsInlineAxis(string text) =>
            text.Length > 0 && System.Text.Rune.TryGetRuneAt(text, 0, out var rune) && rune.Utf16SequenceLength == text.Length && Array.BinarySearch(HorizontalStretchy, rune.Value) >= 0;

        /// <summary>The characters whose own stretch axis is the inline one (arrows, braces, bars), from the operator dictionary's horizontal entries.</summary>
        static readonly int[] HorizontalStretchy =
        [
            0x3D, 0x5E, 0x5F, 0x7E, 0xAF, 0x2C6, 0x2C7, 0x2C9, 0x2CD, 0x2DC, 0x2F7, 0x302, 0x203E, 0x2190, 0x2192, 0x2194, 0x2198, 0x2199, 0x219A, 0x219B,
            0x219C, 0x219D, 0x219E, 0x21A0, 0x21A2, 0x21A3, 0x21A4, 0x21A6, 0x21A9, 0x21AA, 0x21AB, 0x21AC, 0x21AD, 0x21AE, 0x21B4, 0x21B9, 0x21BC, 0x21BD,
            0x21C0, 0x21C1, 0x21C4, 0x21C6, 0x21C7, 0x21C9, 0x21CB, 0x21CC, 0x21CD, 0x21CE, 0x21CF, 0x21D0, 0x21D2, 0x21D4, 0x21DA, 0x21DB, 0x21DC, 0x21DD,
            0x21E0, 0x21E2, 0x21E4, 0x21E5, 0x21E6, 0x21E8, 0x21F0, 0x21F4, 0x21F6, 0x21F7, 0x21F8, 0x21F9, 0x21FA, 0x21FB, 0x21FC, 0x21FD, 0x21FE, 0x21FF,
            0x2322, 0x2323, 0x23B4, 0x23B5, 0x23DC, 0x23DD, 0x23DE, 0x23DF, 0x23E0, 0x23E1, 0x2794, 0x2799, 0x279B, 0x279C, 0x279D, 0x279E, 0x279F, 0x27A0,
            0x27A1, 0x27A5, 0x27A6, 0x27A8, 0x27A9, 0x27AA, 0x27AB, 0x27AC, 0x27AD, 0x27AE, 0x27AF, 0x27B1, 0x27B3, 0x27B5, 0x27B8, 0x27BA, 0x27BB, 0x27BC,
            0x27BD, 0x27BE, 0x27F4, 0x27F5, 0x27F6, 0x27F7, 0x27F8, 0x27F9, 0x27FA, 0x27FB, 0x27FC, 0x27FD, 0x27FE, 0x27FF, 0x2900, 0x2901, 0x2902, 0x2903,
            0x2904, 0x2905, 0x2906, 0x2907, 0x290C, 0x290D, 0x290E, 0x290F, 0x2910, 0x2911, 0x2914, 0x2915, 0x2916, 0x2917, 0x2918, 0x2919, 0x291A, 0x291B,
            0x291C, 0x291D, 0x291E, 0x291F, 0x2920, 0x2942, 0x2943, 0x2944, 0x2945, 0x2946, 0x2947, 0x2948, 0x294A, 0x294B, 0x294E, 0x2950, 0x2952, 0x2953,
            0x2956, 0x2957, 0x295A, 0x295B, 0x295E, 0x295F, 0x2962, 0x2964, 0x2966, 0x2967, 0x2968, 0x2969, 0x296A, 0x296B, 0x296C, 0x296D, 0x2970, 0x2971,
            0x2972, 0x2973, 0x2974, 0x2975, 0x297C, 0x297D, 0x2B04, 0x2B05, 0x2B0C, 0x2B30, 0x2B31, 0x2B32, 0x2B33, 0x2B34, 0x2B35, 0x2B36, 0x2B37, 0x2B38,
            0x2B39, 0x2B3A, 0x2B3B, 0x2B3C, 0x2B3D, 0x2B3E, 0x2B40, 0x2B41, 0x2B42, 0x2B43, 0x2B44, 0x2B45, 0x2B46, 0x2B47, 0x2B48, 0x2B49, 0x2B4A, 0x2B4B,
            0x2B4C, 0x2B60, 0x2B62, 0x2B64, 0x2B6A, 0x2B6C, 0x2B70, 0x2B72, 0x2B7A, 0x2B7C, 0x2B80, 0x2B82, 0x2B84, 0x2B86, 0x2B95, 0x1EEF0, 0x1EEF1,
        ];

        /// <summary>
        /// The form of a core operator (MathML Core 3.2.4.2): its own <c>form</c> attribute when valid, else by where the outermost embellished operator it
        /// belongs to sits among its parent's children that are not space-like, else infix.
        /// </summary>
        public static string FormOf(MathTokenNode core)
        {
            var declared = core.Form?.Trim().ToLowerInvariant();
            if (declared is "prefix" or "infix" or "postfix")
                return declared;

            // The outermost embellished operator: climb while the parent is one whose core is reached through this node.
            MathNode outer = core;
            while (outer.Parent is { } parent && ReferenceEquals(EmbellishingChild(parent), outer) && CoreOperator(parent) is not null)
                outer = parent;

            switch (outer.Parent)
            {
                case MathScriptNode or MathUnderOverNode or MathMultiscriptsNode:
                    return ReferenceEquals(InFlowChildren(outer.Parent).First(), outer) ? "infix" : "postfix";
                case MathRowNode or MathPaddedNode or MathPhantomNode or MathErrorNode or MathRadicalNode { Index: null }:
                {
                    var siblings = InFlowChildren(outer.Parent).Where(c => !IsSpaceLike(c) || ReferenceEquals(c, outer)).ToList();
                    if (siblings.Count > 1)
                    {
                        if (ReferenceEquals(siblings[0], outer)) return "prefix";
                        if (ReferenceEquals(siblings[^1], outer)) return "postfix";
                    }

                    return "infix";
                }
                default:
                    return "infix";
            }
        }

        /// <summary>The properties of a core operator: each attribute that is present wins, else the dictionary's entry for its text and form.</summary>
        public static OperatorProperties PropertiesOf(MathTokenNode core)
        {
            var form = FormOf(core);
            var explicitForm = core.Form?.Trim().ToLowerInvariant() is "prefix" or "infix" or "postfix";

            // An operator that holds elements as well as text has no dictionary entry: its content is not a string of characters (MathML Core 3.2.4.2), so the default properties apply.
            var key = core.HtmlSize is not null ? string.Empty : core.Text;
            var entry = MathOperatorDictionary.Classify(key, form);
            // A vertical line or a tilde operator between operands is the dictionary's ForceDefault (MathML Core B.1): it is not looked up under another form.
            // The character it is classified by: itself, or the one a combining overlay is set on.
            var classified = key.Length == 1 ? key[0] : key.Length == 2 && key[1] is '̸' or '⃒' ? key[0] : ' ';
            var forceDefault = form == "infix" && classified is '|' or '∼';
            if (!explicitForm && !forceDefault && !MathOperatorDictionary.TryClassify(key, form, out _))
            {
                // A form that came from position and found nothing: the standard tries infix, then postfix, then prefix.
                foreach (var alternative in new[] { "infix", "postfix", "prefix" })
                {
                    if (MathOperatorDictionary.TryClassify(key, alternative, out var found))
                    {
                        entry = found;
                        break;
                    }
                }
            }

            return new OperatorProperties(
                core, form, core.LSpace ?? entry.LSpace, core.RSpace ?? entry.RSpace,
                core.Stretchy ?? entry.Stretchy, core.Symmetric ?? entry.Symmetric, core.LargeOp ?? entry.LargeOp, core.MovableLimits ?? entry.MovableLimits,
                core.MinSize, core.MaxSize, IsInlineAxis(core.Text), entry.LSpace, entry.RSpace);
        }
    }
}
