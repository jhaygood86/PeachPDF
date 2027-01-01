using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using PeachBrackets.Css;

namespace PeachBrackets.Dom;

/// <summary>The kind of a <see cref="CssRule"/>, with the numbers the standard's <c>CSSRule.type</c> gives (0 for a kind that has none).</summary>
public enum CssRuleType
{
    /// <summary>A kind with no number of its own: <c>@container</c>, <c>@layer</c>, <c>@property</c> and others.</summary>
    Other = 0,

    /// <summary>A style rule.</summary>
    Style = 1,

    /// <summary><c>@charset</c>.</summary>
    Charset = 2,

    /// <summary><c>@import</c>.</summary>
    Import = 3,

    /// <summary><c>@media</c>.</summary>
    Media = 4,

    /// <summary><c>@font-face</c>.</summary>
    FontFace = 5,

    /// <summary><c>@page</c>.</summary>
    Page = 6,

    /// <summary><c>@keyframes</c>.</summary>
    Keyframes = 7,

    /// <summary>One keyframe of <c>@keyframes</c>.</summary>
    Keyframe = 8,

    /// <summary>A margin box of <c>@page</c>.</summary>
    Margin = 9,

    /// <summary><c>@namespace</c>.</summary>
    Namespace = 10,

    /// <summary><c>@counter-style</c>.</summary>
    CounterStyle = 11,

    /// <summary><c>@supports</c>.</summary>
    Supports = 12,

    /// <summary><c>@font-feature-values</c> (CSSOM's legacy rule number 14).</summary>
    FontFeatureValues = 14,
}

/// <summary>A rule of a style sheet, the standard's <see href="https://developer.mozilla.org/docs/Web/API/CSSRule">CSSRule</see>. The kinds with members of their own are the subclasses; any other is a plain <see cref="CssRule"/>.</summary>
public class CssRule
{
    private static readonly ConditionalWeakTable<Rule, CssRule> Faces = new();

    internal CssRule(Rule inner, CssStyleSheet sheet)
    {
        Inner = inner;
        Sheet = sheet;
    }

    internal Rule Inner { get; }

    internal CssStyleSheet Sheet { get; }

    internal static CssRule For(Rule rule, CssStyleSheet sheet)
    {
        if (!Faces.TryGetValue(rule, out var face))
        {
            face = rule switch
            {
                StyleRule style => new CssStyleRule(style, sheet),
                MediaRule media => new CssMediaRule(media, sheet),
                SupportsRule supports => new CssSupportsRule(supports, sheet),
                ContainerRule container => new CssContainerRule(container, sheet),
                LayerRule layer => new CssLayerBlockRule(layer, sheet),
                LayerStatementRule statement => new CssLayerStatementRule(statement, sheet),
                ImportRule import => new CssImportRule(import, sheet),
                FontFaceRule fontFace => new CssFontFaceRule(fontFace, sheet),
                PageRule page => new CssPageRule(page, sheet),
                NamespaceRule ns => new CssNamespaceRule(ns, sheet),
                KeyframesRule keyframes => new CssKeyframesRule(keyframes, sheet),
                KeyframeRule keyframe => new CssKeyframeRule(keyframe, sheet),
                CounterStyleRule counter => new CssCounterStyleRule(counter, sheet),
                PropertyRule property => new CssPropertyRule(property, sheet),
                GroupingRule grouping => new CssGroupingRule(grouping, sheet),
                _ => new CssRule(rule, sheet),
            };
            Faces.Add(rule, face);
        }

        return face;
    }

    /// <summary>The kind of the rule.</summary>
    public CssRuleType Type => Inner.Type switch
    {
        Css.RuleType.Style => CssRuleType.Style,
        Css.RuleType.Charset => CssRuleType.Charset,
        Css.RuleType.Import => CssRuleType.Import,
        Css.RuleType.Media => CssRuleType.Media,
        Css.RuleType.FontFace => CssRuleType.FontFace,
        Css.RuleType.Page => CssRuleType.Page,
        Css.RuleType.Keyframes => CssRuleType.Keyframes,
        Css.RuleType.Keyframe => CssRuleType.Keyframe,
        Css.RuleType.MarginBox => CssRuleType.Margin,
        Css.RuleType.Namespace => CssRuleType.Namespace,
        Css.RuleType.CounterStyle => CssRuleType.CounterStyle,
        Css.RuleType.Supports => CssRuleType.Supports,
        Css.RuleType.FontFeatureValues => CssRuleType.FontFeatureValues,
        _ => CssRuleType.Other,
    };

    /// <summary>The rule as CSS text. Setting it is ignored, as the standard says.</summary>
    public string CssText => Inner.Text;

    /// <summary>The rule this rule is in, or null for a rule at the top of a sheet.</summary>
    public CssRule? ParentRule => Inner.Parent is Rule parent ? For(parent, Sheet) : null;

    /// <summary>The sheet the rule is in.</summary>
    public CssStyleSheet ParentStyleSheet => Sheet;

    // A text that is not one rule is a syntax error, as the standard says: the parser takes anything, and gives a rule of no kind for what it does not know.
    internal static void CheckIsOneRule(string text)
    {
        Rule? rule;
        try
        {
            rule = StylesheetParser.Default.ParseRule(text);
        }
        catch (ParseException error)
        {
            throw Refused(error);
        }

        // A rule that is not an at-rule has a block; the parser is lenient with one that is cut short.
        var trimmed = text.Trim();
        if (rule is null or UnknownRule || (!trimmed.StartsWith('@') && !trimmed.EndsWith('}')))
        {
            throw new DomException(DomException.SyntaxError, "The text is not a rule.");
        }
    }

    internal static DomException Refused(ParseException error) => error.Message switch
    {
        "Invalid index" => new DomException(DomException.IndexSizeError, "The index is larger than the number of rules."),
        var message when message.StartsWith("Cannot ", StringComparison.Ordinal) => new DomException(DomException.HierarchyRequestError, message),
        var message => new DomException(DomException.SyntaxError, message),
    };

    /// <summary>The rule as CSS text.</summary>
    public override string ToString() => CssText;
}

/// <summary>A rule that holds rules (<c>@media</c>, <c>@supports</c>, <c>@layer</c>...), the standard's <c>CSSGroupingRule</c>.</summary>
public class CssGroupingRule : CssRule
{
    internal CssGroupingRule(GroupingRule inner, CssStyleSheet sheet) : base(inner, sheet)
    {
    }

    private GroupingRule Grouping => (GroupingRule)Inner;

    /// <summary>The rules inside.</summary>
    public CssRuleList CssRules => new(Sheet, () => Grouping.Rules);

    /// <summary>Parses a rule and puts it inside.</summary>
    /// <param name="rule">the rule as CSS text</param>
    /// <param name="index">where to put it</param>
    /// <returns>the index</returns>
    /// <exception cref="DomException">the text is not one rule, the index is too large, or the rule cannot go there</exception>
    public int InsertRule(string rule, int index = 0)
    {
        ArgumentNullException.ThrowIfNull(rule);
        CheckIsOneRule(rule);
        try
        {
            Grouping.Insert(rule, index);
        }
        catch (ParseException error)
        {
            throw Refused(error);
        }

        Sheet.Changed();
        return index;
    }

    /// <summary>Takes a rule from inside.</summary>
    /// <param name="index">the rule's index</param>
    /// <exception cref="DomException">there is no such rule</exception>
    public void DeleteRule(int index)
    {
        try
        {
            Grouping.RemoveAt(index);
        }
        catch (ParseException error)
        {
            throw Refused(error);
        }

        Sheet.Changed();
    }
}

/// <summary>A rule with a selector and declarations, the standard's <c>CSSStyleRule</c>.</summary>
public sealed class CssStyleRule : CssRule
{
    internal CssStyleRule(StyleRule inner, CssStyleSheet sheet) : base(inner, sheet)
    {
    }

    private StyleRule Style_ => (StyleRule)Inner;

    /// <summary>The selector as text. Setting it to something that is not a selector changes nothing.</summary>
    public string SelectorText
    {
        get => SpaceCommas(Style_.SelectorText);
        set
        {
            try
            {
                Style_.SelectorText = value ?? string.Empty;
            }
            catch (ParseException)
            {
                return;
            }

            Sheet.Changed();
        }
    }

    // The standard writes a selector list with a space after each comma that separates the selectors (not one inside parentheses, brackets or a string).
    internal static string SpaceCommas(string text)
    {
        if (!text.Contains(','))
        {
            return text;
        }

        var result = new System.Text.StringBuilder(text.Length + 4);
        var depth = 0;
        var quote = '\0';
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quote != '\0')
            {
                if (c == '\\' && i + 1 < text.Length)
                {
                    result.Append(c);
                    c = text[++i];
                }
                else if (c == quote)
                {
                    quote = '\0';
                }
            }
            else if (c is '"' or '\'')
            {
                quote = c;
            }
            else if (c is '(' or '[')
            {
                depth++;
            }
            else if (c is ')' or ']')
            {
                depth--;
            }

            result.Append(c);
            if (c == ',' && quote == '\0' && depth == 0 && (i + 1 >= text.Length || text[i + 1] != ' '))
            {
                result.Append(' ');
            }
        }

        return result.ToString();
    }

    /// <summary>The declarations of the rule: live.</summary>
    public CssStyleDeclaration Style => new(Style_.Style, Sheet);

    /// <summary>The rules written inside this one (CSS nesting).</summary>
    public CssRuleList CssRules => new(Sheet, () => Style_.NestedRules);
}

/// <summary><c>@media</c>, the standard's <c>CSSMediaRule</c>.</summary>
public sealed class CssMediaRule : CssGroupingRule
{
    internal CssMediaRule(MediaRule inner, CssStyleSheet sheet) : base(inner, sheet)
    {
    }

    /// <summary>The media queries.</summary>
    public MediaList Media => new(Sheet, ((MediaRule)Inner).Media);

    /// <summary>The queries as text.</summary>
    public string ConditionText => ((MediaRule)Inner).ConditionText;
}

/// <summary><c>@supports</c>, the standard's <c>CSSSupportsRule</c>.</summary>
public sealed class CssSupportsRule : CssGroupingRule
{
    internal CssSupportsRule(SupportsRule inner, CssStyleSheet sheet) : base(inner, sheet)
    {
    }

    /// <summary>The condition as text.</summary>
    public string ConditionText => ((SupportsRule)Inner).ConditionText;
}

/// <summary><c>@container</c>, the standard's <c>CSSContainerRule</c>.</summary>
public sealed class CssContainerRule : CssGroupingRule
{
    internal CssContainerRule(ContainerRule inner, CssStyleSheet sheet) : base(inner, sheet)
    {
    }

    /// <summary>The name of the container the rule asks about, or the empty string.</summary>
    public string ContainerName => ((ContainerRule)Inner).Name ?? string.Empty;

    /// <summary>The condition as text.</summary>
    public string ContainerQuery => ((ContainerRule)Inner).ConditionText;
}

/// <summary><c>@layer name { ... }</c>, the standard's <c>CSSLayerBlockRule</c>.</summary>
public sealed class CssLayerBlockRule : CssGroupingRule
{
    internal CssLayerBlockRule(LayerRule inner, CssStyleSheet sheet) : base(inner, sheet)
    {
    }

    /// <summary>The name of the layer, or the empty string.</summary>
    public string Name => ((LayerRule)Inner).Name ?? string.Empty;
}

/// <summary><c>@layer a, b;</c>, the standard's <c>CSSLayerStatementRule</c>.</summary>
public sealed class CssLayerStatementRule : CssRule
{
    internal CssLayerStatementRule(LayerStatementRule inner, CssStyleSheet sheet) : base(inner, sheet)
    {
    }

    /// <summary>The names of the layers.</summary>
    public IReadOnlyList<string> NameList => [.. ((LayerStatementRule)Inner).Names];
}

/// <summary><c>@import</c>, the standard's <c>CSSImportRule</c>.</summary>
public sealed class CssImportRule : CssRule
{
    internal CssImportRule(ImportRule inner, CssStyleSheet sheet) : base(inner, sheet)
    {
    }

    /// <summary>The address of the sheet that is imported.</summary>
    public string Href => ((ImportRule)Inner).Href ?? string.Empty;

    /// <summary>The media the import applies to.</summary>
    public MediaList Media => new(Sheet, ((ImportRule)Inner).Media);

    /// <summary>The imported sheet, which is not loaded here: null.</summary>
    public CssStyleSheet? StyleSheet => null;
}

/// <summary><c>@font-face</c>, the standard's <c>CSSFontFaceRule</c>.</summary>
public sealed class CssFontFaceRule : CssRule
{
    internal CssFontFaceRule(FontFaceRule inner, CssStyleSheet sheet) : base(inner, sheet)
    {
    }

    /// <summary>The descriptors of the rule.</summary>
    public CssStyleDeclaration Style => new((FontFaceRule)Inner, Sheet);
}

/// <summary><c>@page</c>, the standard's <c>CSSPageRule</c>.</summary>
public sealed class CssPageRule : CssRule
{
    internal CssPageRule(PageRule inner, CssStyleSheet sheet) : base(inner, sheet)
    {
    }

    /// <summary>The page selector as text.</summary>
    public string SelectorText => ((PageRule)Inner).SelectorText ?? string.Empty;

    /// <summary>The declarations of the rule: live.</summary>
    public CssStyleDeclaration Style => new(((PageRule)Inner).Style, Sheet);
}

/// <summary><c>@namespace</c>, the standard's <c>CSSNamespaceRule</c>.</summary>
public sealed class CssNamespaceRule : CssRule
{
    internal CssNamespaceRule(NamespaceRule inner, CssStyleSheet sheet) : base(inner, sheet)
    {
    }

    /// <summary>The namespace.</summary>
    public string NamespaceUri => ((NamespaceRule)Inner).NamespaceUri ?? string.Empty;

    /// <summary>The prefix, or the empty string.</summary>
    public string Prefix => ((NamespaceRule)Inner).Prefix ?? string.Empty;
}

/// <summary><c>@keyframes</c>, the standard's <c>CSSKeyframesRule</c>.</summary>
public sealed class CssKeyframesRule : CssRule
{
    internal CssKeyframesRule(KeyframesRule inner, CssStyleSheet sheet) : base(inner, sheet)
    {
    }

    private KeyframesRule Keyframes => (KeyframesRule)Inner;

    /// <summary>The name of the animation.</summary>
    public string Name
    {
        get => Keyframes.Name ?? string.Empty;
        set
        {
            Keyframes.Name = value ?? string.Empty;
            Sheet.Changed();
        }
    }

    /// <summary>The keyframes.</summary>
    public CssRuleList CssRules => new(Sheet, () => Keyframes.Rules);

    /// <summary>Parses a keyframe and adds it.</summary>
    /// <param name="rule">the keyframe as CSS text</param>
    public void AppendRule(string rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        try
        {
            Keyframes.Add(rule);
        }
        catch (ParseException)
        {
            return;
        }

        Sheet.Changed();
    }

    /// <summary>Takes out the keyframe with a key.</summary>
    /// <param name="select">the key, such as <c>50%</c></param>
    public void DeleteRule(string select)
    {
        ArgumentNullException.ThrowIfNull(select);
        Keyframes.Remove(select);
        Sheet.Changed();
    }

    /// <summary>The last keyframe with a key, or null.</summary>
    /// <param name="select">the key, such as <c>50%</c></param>
    /// <returns>the keyframe, or null</returns>
    public CssKeyframeRule? FindRule(string select)
    {
        ArgumentNullException.ThrowIfNull(select);
        return Keyframes.Find(select) is KeyframeRule found ? (CssKeyframeRule)For(found, Sheet) : null;
    }
}

/// <summary>One keyframe of <c>@keyframes</c>, the standard's <c>CSSKeyframeRule</c>.</summary>
public sealed class CssKeyframeRule : CssRule
{
    internal CssKeyframeRule(KeyframeRule inner, CssStyleSheet sheet) : base(inner, sheet)
    {
    }

    /// <summary>The key as text, such as <c>50%</c>.</summary>
    public string KeyText => ((KeyframeRule)Inner).KeyText ?? string.Empty;

    /// <summary>The declarations of the keyframe: live.</summary>
    public CssStyleDeclaration Style => new(((KeyframeRule)Inner).Style, Sheet);
}

/// <summary><c>@counter-style</c>, the standard's <c>CSSCounterStyleRule</c>.</summary>
public sealed class CssCounterStyleRule : CssRule
{
    internal CssCounterStyleRule(CounterStyleRule inner, CssStyleSheet sheet) : base(inner, sheet)
    {
    }

    /// <summary>The name of the style.</summary>
    public string Name => ((CounterStyleRule)Inner).Name ?? string.Empty;

    /// <summary>The descriptors of the rule.</summary>
    public CssStyleDeclaration Style => new((CounterStyleRule)Inner, Sheet);
}

/// <summary><c>@property</c>, the standard's <c>CSSPropertyRule</c>.</summary>
public sealed class CssPropertyRule : CssRule
{
    internal CssPropertyRule(PropertyRule inner, CssStyleSheet sheet) : base(inner, sheet)
    {
    }

    /// <summary>The name of the custom property.</summary>
    public string Name => ((PropertyRule)Inner).Name ?? string.Empty;

    /// <summary>The syntax, as text.</summary>
    public string Syntax => ((PropertyRule)Inner).Syntax ?? string.Empty;

    /// <summary>Whether the property is inherited.</summary>
    public bool Inherits => string.Equals(((PropertyRule)Inner).Inherits, "true", StringComparison.OrdinalIgnoreCase);

    /// <summary>The initial value as text, or null when the rule gives none.</summary>
    public string? InitialValue => ((PropertyRule)Inner).InitialValue;
}
