using System.Collections.Generic;
using PeachDrawing.Core;

namespace PeachBrackets.MathML
{
    /// <summary>
    /// A minimal, source-agnostic view of one node of a MathML element tree, so
    /// <see cref="MathTreeBuilder"/> can build the same <see cref="MathNode"/> tree regardless of where
    /// the underlying markup came from. Only one implementation exists today
    /// (<see cref="CssBoxMathSourceNode"/>, wrapping an inline <c>&lt;math&gt;</c>'s already-parsed
    /// <c>CssBox</c> subtree) - unlike SVG's <c>ISvgSourceNode</c>, MathML has no standalone-document
    /// entry point (no <c>&lt;img src="x.mml"&gt;</c> equivalent) - but the seam is kept for symmetry
    /// with that precedent and so unit tests can build a tree from a lightweight fake without a real
    /// HTML parse.
    /// <para>
    /// Deliberately does not expose CSS cascade/style-matching hooks the way <c>ISvgSourceNode</c>
    /// does: MathML's own attributes (<c>mathvariant</c>, <c>displaystyle</c>, <c>scriptlevel</c>,
    /// <c>stretchy</c>, ...) are plain XML attributes, not CSS properties, so there is nothing here to
    /// match against a stylesheet. Genuine CSS properties that do apply to math content (<c>color</c>,
    /// <c>font-family</c>, <c>font-size</c>) have already been fully cascaded by the time this node is
    /// read - see <see cref="PaintColor"/>/<see cref="FontSizePt"/> - exactly the same way SVG reads
    /// already-cascaded values for the properties it doesn't have its own presentation-attribute
    /// registry for.
    /// </para>
    /// </summary>
    internal interface IMathSourceNode
    {
        /// <summary>The element's tag name, in its original document case (e.g. "mfrac").</summary>
        string Name { get; }

        /// <summary>Gets the value of an attribute by its original-case name, or null if not present.</summary>
        string? GetAttribute(string name);

        /// <summary>Every attribute this element carries, name to value - used only by
        /// <see cref="MathMlSerializer"/> to re-serialize the authored markup (e.g. for the <c>/AF</c>
        /// MathML-source attachment on a tagged <c>Formula</c> structure element), not by
        /// <see cref="MathTreeBuilder"/> itself, which reads named attributes directly.</summary>
        IEnumerable<KeyValuePair<string, string>> Attributes { get; }

        /// <summary>This node's direct child elements, in document order (text nodes are not included -
        /// see <see cref="GetTextContent"/>).</summary>
        IEnumerable<IMathSourceNode> Children { get; }

        /// <summary>The concatenated text content of this node's children - meaningful only for a token
        /// element (<c>mi</c>/<c>mn</c>/<c>mo</c>/<c>mtext</c>/<c>ms</c>), whose children are text runs,
        /// not further MathML elements.</summary>
        string GetTextContent();

        /// <summary>This element's already-cascaded CSS <c>color</c> (<c>CssBox.ActualColor</c> for the
        /// live-DOM implementation) - MathML's own <c>mathcolor</c> attribute, when present, overrides
        /// this at build time (see <see cref="MathTreeBuilder"/>).</summary>
        PaintColor PaintColor { get; }

        /// <summary>This element's already-cascaded CSS <c>font-size</c>, in points
        /// (<c>CssBox.ActualFont.Size</c> for the live-DOM implementation) - the base <c>mathsize</c>
        /// resolves relative to.</summary>
        double FontSizePt { get; }

        /// <summary>Resolves this element's own font-family/style/weight at an explicit point size
        /// (<c>CssBox.GetActualFontAtSize</c> for the live-DOM implementation) - used by
        /// <c>MathLayoutEngine</c> to get the math typeface at each distinct scriptlevel-scaled size a
        /// formula needs, without re-deriving which size to use.</summary>
        Font GetFontAtSize(double sizePt);

        /// <summary>The font that draws <paramref name="codepoint"/> at this size when the element's own font has no glyph for it: the next family in its
        /// <c>font-family</c> stack that does, else any font the host knows. Null when the source has no way to look one up.</summary>
        Font? GetFontForCodepoint(double sizePt, System.Text.Rune codepoint) => null;

        /// <summary>The element's <c>line-height</c> in layout units when it declares one (what its <c>lh</c> lengths are), else null.</summary>
        double? DeclaredLineHeight => null;

        /// <summary>Whether the element's own <c>font-size</c> was declared (so the automatic scaling by <c>math-depth</c> does not apply to it).</summary>
        bool FontSizeDeclared => false;

        /// <summary>The viewport's width and height in layout units, for the viewport units, or null.</summary>
        (double Width, double Height)? ViewportSize => null;

        /// <summary>What an author's CSS <c>math-style</c> says for this element when it differs from what the element would
        /// otherwise have: true for <c>normal</c> (display style), false for <c>compact</c>, null for no change (or no CSS at all).</summary>
        bool? CssDisplayStyle => null;

        /// <summary>The element's own <c>math-depth</c> declaration text when it differs from its parent's, else null.</summary>
        string? CssMathDepth => null;

        /// <summary>The CSS box this node was read from, when it was read from one (null for a source element): the layout reports each element's rectangle back onto it.</summary>
        PeachBrackets.Html.Dom.CssBox? Box => null;

        /// <summary>For a token that holds HTML: the size of what the box layout made of it and where its first line's baseline is (layout units), else null.</summary>
        (double Width, double Height, double Baseline)? HtmlContentSize => null;

        /// <summary>Whether that content is text and inline elements alone, so the token is as tall as the ink of its text, as a token without elements is.</summary>
        bool HtmlContentIsInline => false;

        /// <summary>Whether that content is text in the token's own style alone, so the token is drawn as its text.</summary>
        bool HtmlContentIsUniformText => false;
    }
}
