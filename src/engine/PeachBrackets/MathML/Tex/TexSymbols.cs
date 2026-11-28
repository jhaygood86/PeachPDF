using System.Collections.Frozen;
using System.Collections.Generic;

namespace PeachBrackets.MathML.Tex;

/// <summary>How a TeX symbol takes part in a formula: the MathML element it becomes and how it is spaced.</summary>
internal enum TexSymbolKind
{
    /// <summary>An identifier: <c>&lt;mi&gt;</c> (Greek letters and the like).</summary>
    Identifier,

    /// <summary>An operator, relation, punctuation or delimiter: <c>&lt;mo&gt;</c>, with the spacing the operator dictionary gives it.</summary>
    Operator,

    /// <summary>A large operator that takes its limits above and below in display style (<c>\sum</c>).</summary>
    LimitsOperator,

    /// <summary>A large operator whose scripts stay at the side (<c>\int</c>).</summary>
    SideOperator,

    /// <summary>An <c>&lt;mo&gt;</c> that never stretches (<c>\cdots</c>, a ordinary symbol with an operator glyph).</summary>
    Fixed,
}

/// <summary>The command tables of the LaTeX math converter.</summary>
internal static class TexSymbols
{
    private static readonly FrozenDictionary<string, (string Text, TexSymbolKind Kind)> Table = Build();

    private static FrozenDictionary<string, (string, TexSymbolKind)> Build()
    {
        var table = new Dictionary<string, (string, TexSymbolKind)>(System.StringComparer.Ordinal);

        void Add(TexSymbolKind kind, string pairs)
        {
            foreach (var pair in pairs.Split(' ', System.StringSplitOptions.RemoveEmptyEntries))
            {
                var at = pair.IndexOf('=');
                table[pair[..at]] = (pair[(at + 1)..], kind);
            }
        }

        // Greek (lower case are italic by math-auto, capitals stay upright).
        Add(TexSymbolKind.Identifier,
            "alpha=α beta=β gamma=γ delta=δ epsilon=ϵ varepsilon=ε zeta=ζ eta=η theta=θ vartheta=ϑ iota=ι kappa=κ lambda=λ mu=μ nu=ν xi=ξ omicron=ο pi=π varpi=ϖ rho=ρ varrho=ϱ sigma=σ varsigma=ς tau=τ upsilon=υ phi=ϕ varphi=φ chi=χ psi=ψ omega=ω " +
            "Gamma=Γ Delta=Δ Theta=Θ Lambda=Λ Xi=Ξ Pi=Π Sigma=Σ Upsilon=Υ Phi=Φ Psi=Ψ Omega=Ω " +
            "ell=ℓ hbar=ℏ imath=ı jmath=ȷ aleph=ℵ beth=ℶ gimel=ℷ wp=℘ Re=ℜ Im=ℑ partial=∂ nabla=∇ infty=∞ emptyset=∅ varnothing=∅ " +
            "forall=∀ exists=∃ nexists=∄ neg=¬ lnot=¬ top=⊤ bot=⊥ angle=∠ triangle=△ prime=′ backslash=∖ surd=√ Box=□ square=□ checkmark=✓");

        // Binary operators and relations (the dictionary spaces them).
        Add(TexSymbolKind.Operator,
            "pm=± mp=∓ times=× div=÷ cdot=⋅ ast=∗ star=⋆ circ=∘ bullet=∙ oplus=⊕ ominus=⊖ otimes=⊗ oslash=⊘ odot=⊙ cap=∩ cup=∪ uplus=⊎ sqcap=⊓ sqcup=⊔ vee=∨ lor=∨ wedge=∧ land=∧ setminus=∖ wr=≀ dagger=† ddagger=‡ amalg=⨿ " +
            "leq=≤ le=≤ geq=≥ ge=≥ neq=≠ ne=≠ equiv=≡ approx=≈ sim=∼ simeq=≃ cong=≅ propto=∝ doteq=≐ ll=≪ gg=≫ prec=≺ succ=≻ preceq=⪯ succeq=⪰ subset=⊂ supset=⊃ subseteq=⊆ supseteq=⊇ sqsubseteq=⊑ sqsupseteq=⊒ in=∈ ni=∋ notin=∉ " +
            "vdash=⊢ dashv=⊣ models=⊨ perp=⟂ parallel=∥ mid=∣ asymp=≍ bowtie=⋈ smile=⌣ frown=⌢ " +
            "leftarrow=← gets=← rightarrow=→ to=→ leftrightarrow=↔ Leftarrow=⇐ Rightarrow=⇒ Leftrightarrow=⇔ implies=⟹ iff=⟺ impliedby=⟸ uparrow=↑ downarrow=↓ updownarrow=↕ Uparrow=⇑ Downarrow=⇓ mapsto=↦ longmapsto=⟼ hookrightarrow=↪ hookleftarrow=↩ " +
            "longrightarrow=⟶ longleftarrow=⟵ longleftrightarrow=⟷ Longrightarrow=⟹ Longleftarrow=⟸ Longleftrightarrow=⟺ nearrow=↗ searrow=↘ swarrow=↙ nwarrow=↖ rightharpoonup=⇀ leftharpoonup=↼ rightleftharpoons=⇌ " +
            "colon=: comma=, lbrace={ rbrace=} langle=⟨ rangle=⟩ lceil=⌈ rceil=⌉ lfloor=⌊ rfloor=⌋ lvert=| rvert=| lVert=‖ rVert=‖ vert=| Vert=‖ lbrack=[ rbrack=]");

        Add(TexSymbolKind.Fixed, "ldots=… dots=… cdots=⋯ vdots=⋮ ddots=⋱ dotsc=… dotsb=⋯ mathellipsis=…");

        // Large operators.
        Add(TexSymbolKind.LimitsOperator,
            "sum=∑ prod=∏ coprod=∐ bigcup=⋃ bigcap=⋂ bigsqcup=⨆ bigvee=⋁ bigwedge=⋀ bigoplus=⨁ bigotimes=⨂ bigodot=⨀ biguplus=⨄");
        Add(TexSymbolKind.SideOperator, "int=∫ iint=∬ iiint=∭ oint=∮ oiint=∯ intop=∫");

        return table.ToFrozenDictionary(System.StringComparer.Ordinal);
    }

    public static bool TryGet(string name, out (string Text, TexSymbolKind Kind) symbol) => Table.TryGetValue(name, out symbol);

    /// <summary>Named functions: upright identifiers followed by the function application mark; the ones with limits take them under in display style.</summary>
    public static readonly FrozenSet<string> Functions = new[]
    {
        "sin", "cos", "tan", "cot", "sec", "csc", "arcsin", "arccos", "arctan", "sinh", "cosh", "tanh", "coth", "log", "ln", "lg", "exp", "deg", "dim", "hom", "ker", "arg", "Pr",
        "gcd", "det", "inf", "sup", "lim", "liminf", "limsup", "max", "min",
    }.ToFrozenSet(System.StringComparer.Ordinal);

    /// <summary>The functions that put their scripts under and over in display style.</summary>
    public static readonly FrozenSet<string> LimitFunctions = new[] { "lim", "liminf", "limsup", "max", "min", "inf", "sup", "det", "gcd", "Pr" }.ToFrozenSet(System.StringComparer.Ordinal);

    /// <summary>Commands that put something over (accent) or under a base: name -> (character, over?).</summary>
    public static readonly FrozenDictionary<string, (string Mark, bool Over, bool Wide)> Accents = new Dictionary<string, (string, bool, bool)>
    {
        ["hat"] = ("^", true, false), ["widehat"] = ("^", true, true), ["check"] = ("ˇ", true, false), ["tilde"] = ("~", true, false), ["widetilde"] = ("~", true, true),
        ["acute"] = ("´", true, false), ["grave"] = ("`", true, false), ["dot"] = ("˙", true, false), ["ddot"] = ("¨", true, false), ["breve"] = ("˘", true, false),
        ["bar"] = ("¯", true, false), ["vec"] = ("→", true, false), ["overrightarrow"] = ("→", true, true), ["overleftarrow"] = ("←", true, true), ["overline"] = ("¯", true, true),
        ["underline"] = ("¯", false, true), ["overbrace"] = ("⏞", true, true), ["underbrace"] = ("⏟", false, true), ["underrightarrow"] = ("→", false, true), ["underleftarrow"] = ("←", false, true),
    }.ToFrozenDictionary(System.StringComparer.Ordinal);

    /// <summary>The spaces, in em: <c>\,</c> and the like.</summary>
    public static readonly FrozenDictionary<string, double> Spaces = new Dictionary<string, double>
    {
        [","] = 3.0 / 18, ["thinspace"] = 3.0 / 18, [":"] = 4.0 / 18, ["medspace"] = 4.0 / 18, [";"] = 5.0 / 18, ["thickspace"] = 5.0 / 18, ["!"] = -3.0 / 18,
        ["negthinspace"] = -3.0 / 18, ["quad"] = 1, ["qquad"] = 2, [" "] = 0.25, ["enspace"] = 0.5,
    }.ToFrozenDictionary(System.StringComparer.Ordinal);

    /// <summary>Maps a letter or digit to the math alphanumeric of a font command, or null when the variant leaves it as it is.</summary>
    public static string? Styled(string variant, char c)
    {
        static string Cp(int code) => char.ConvertFromUtf32(code);

        var upper = c is >= 'A' and <= 'Z';
        var lower = c is >= 'a' and <= 'z';
        var digit = c is >= '0' and <= '9';
        if (!upper && !lower && !digit)
            return null;

        switch (variant)
        {
            case "bold":
                return upper ? Cp(0x1D400 + (c - 'A')) : lower ? Cp(0x1D41A + (c - 'a')) : Cp(0x1D7CE + (c - '0'));
            case "sans":
                return upper ? Cp(0x1D5A0 + (c - 'A')) : lower ? Cp(0x1D5BA + (c - 'a')) : Cp(0x1D7E2 + (c - '0'));
            case "mono":
                return upper ? Cp(0x1D670 + (c - 'A')) : lower ? Cp(0x1D68A + (c - 'a')) : Cp(0x1D7F6 + (c - '0'));
            case "bb":
                if (digit) return Cp(0x1D7D8 + (c - '0'));
                if (upper)
                    return c switch { 'C' => "ℂ", 'H' => "ℍ", 'N' => "ℕ", 'P' => "ℙ", 'Q' => "ℚ", 'R' => "ℝ", 'Z' => "ℤ", _ => Cp(0x1D538 + (c - 'A')) };
                return Cp(0x1D552 + (c - 'a'));
            case "cal":
                if (upper)
                    return c switch { 'B' => "ℬ", 'E' => "ℰ", 'F' => "ℱ", 'H' => "ℋ", 'I' => "ℐ", 'L' => "ℒ", 'M' => "ℳ", 'R' => "ℛ", _ => Cp(0x1D49C + (c - 'A')) };
                return lower ? (c switch { 'e' => "ℯ", 'g' => "ℊ", 'o' => "ℴ", _ => Cp(0x1D4B6 + (c - 'a')) }) : null;
            case "frak":
                if (upper)
                    return c switch { 'C' => "ℭ", 'H' => "ℌ", 'I' => "ℑ", 'R' => "ℜ", 'Z' => "ℨ", _ => Cp(0x1D504 + (c - 'A')) };
                return lower ? Cp(0x1D51E + (c - 'a')) : null;
            case "it":
                return upper ? Cp(0x1D434 + (c - 'A')) : lower ? (c == 'h' ? "ℎ" : Cp(0x1D44E + (c - 'a'))) : null;
            default:
                return null;
        }
    }
}
