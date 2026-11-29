using PeachDrawing.Core;

namespace PeachBrackets.MathML
{
    /// <summary>
    /// The inherited build-time context threaded through <see cref="MathTreeBuilder"/>'s recursion -
    /// mirrors <c>SvgTreeBuilder</c>'s own <c>InheritedPaint</c>/<c>FontContext</c> records. Carries
    /// only what MathML Core's schema-specific rules actually inherit or override structurally
    /// (<see cref="DisplayStyle"/>/<see cref="ScriptLevel"/>/<see cref="FontSizePt"/> - see MathML 3
    /// §3.3.4's per-element default-rendering rules); <see cref="MathNode.PaintColor"/> is resolved directly
    /// per node from its own already-CSS-cascaded color plus any <c>mathcolor</c> override, with no
    /// inheritance bookkeeping needed here (CSS's own inheritance already did that work).
    /// </summary>
    internal readonly record struct MathBuildContext(
        bool DisplayStyle,
        int ScriptLevel,
        double FontSizePt,
        RenderContext RenderContext)
    {
        /// <summary>How the font of the enclosing element is resolved at a size: the root's, until an element has a font of its own.</summary>
        public System.Func<double, Font>? FontResolver { get; init; }

        /// <summary>Whether the content is in the cramped style (<c>math-shift: compact</c>): what is set under a radical's bar, in a denominator or a subscript, and what inherits it.</summary>
        public bool Cramped { get; init; }
    }
}
