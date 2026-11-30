using Jint;
using Jint.Native;
using Jint.Native.Object;
using Jint.Native.Symbol;
using Jint.Runtime;
using Jint.Runtime.Descriptors;
using PeachBrackets.Dom;
using PeachBrackets.ScriptHosting;
using System;
using System.Collections.Generic;
using System.Linq;

namespace PeachBrackets.Scripting.Internal;

/// <summary>A style sheet, a rule or a media list as a script sees it: the face of the DOM's own object.</summary>
internal sealed class CssFace(Engine engine, ObjectInstance prototype, object core) : ObjectInstance(engine)
{
    public object Core { get; } = core;

    /// <summary>What was made of the object once, so the same object comes back each time (<c>rule.style === rule.style</c>).</summary>
    public Dictionary<string, JsValue> Cache { get; } = [];

    internal void SetPrototype() => Prototype = prototype;
}

/// <summary>A list the DOM keeps (rules, sheets, media) with indexed access.</summary>
internal sealed class CssListFace : ObjectInstance
{
    private readonly Func<int> _count;
    private readonly Func<int, JsValue> _at;

    public CssListFace(Engine engine, ObjectInstance prototype, Func<int> count, Func<int, JsValue> at) : base(engine)
    {
        Prototype = prototype;
        _count = count;
        _at = at;
    }

    public int Count => _count();

    public JsValue At(int index) => _at(index);

    public override JsValue Get(JsValue property, JsValue receiver)
    {
        if (property.IsString() && uint.TryParse(property.AsString(), out var index))
            return index < _count() ? _at((int)index) : JsValue.Undefined;

        return base.Get(property, receiver);
    }

    public override List<JsValue> GetOwnPropertyKeys(Types types = Types.String | Types.Symbol)
    {
        var keys = new List<JsValue>();
        if ((types & Types.String) != 0)
        {
            for (var i = 0; i < _count(); i++)
                keys.Add(i.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        keys.AddRange(base.GetOwnPropertyKeys(types));
        return keys;
    }

    public override PropertyDescriptor GetOwnProperty(JsValue property)
    {
        if (property.IsString() && uint.TryParse(property.AsString(), out var index) && index < _count())
            return new PropertyDescriptor(_at((int)index), PropertyFlag.Enumerable | PropertyFlag.Configurable);

        return base.GetOwnProperty(property);
    }
}

internal sealed partial class ScriptRuntime
{
    private readonly Dictionary<string, ObjectInstance> _cssPrototypes = [];
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, CssFace> _cssFaces = new();
    private ObjectInstance _cssRuleListPrototype = null!;
    private ObjectInstance _styleSheetListPrototype = null!;
    private ObjectInstance _mediaListPrototype = null!;
    private ObjectInstance _cssRulePrototype = null!;

    // The face a DOM object of the style sheet model has: one for as long as the object lives.
    private JsValue CssFaceOf(object? core)
    {
        if (core is null)
            return JsValue.Null;

        if (_cssFaces.TryGetValue(core, out var existing))
            return existing;

        var name = core switch
        {
            CssStyleSheet => "CSSStyleSheet",
            CssStyleRule => "CSSStyleRule",
            CssMediaRule => "CSSMediaRule",
            CssSupportsRule => "CSSSupportsRule",
            CssContainerRule => "CSSContainerRule",
            CssLayerBlockRule => "CSSLayerBlockRule",
            CssLayerStatementRule => "CSSLayerStatementRule",
            CssImportRule => "CSSImportRule",
            CssFontFaceRule => "CSSFontFaceRule",
            CssPageRule => "CSSPageRule",
            CssNamespaceRule => "CSSNamespaceRule",
            CssKeyframesRule => "CSSKeyframesRule",
            CssKeyframeRule => "CSSKeyframeRule",
            CssCounterStyleRule => "CSSCounterStyleRule",
            CssPropertyRule => "CSSPropertyRule",
            CssGroupingRule => "CSSGroupingRule",
            MediaList => "MediaList",
            _ => "CSSRule",
        };
        var face = new CssFace(Engine, _cssPrototypes[name], core);
        face.SetPrototype();
        _cssFaces.Add(core, face);
        return face;
    }

    private static object CssCore(JsValue self) => (self as CssFace)?.Core ?? throw new JavaScriptException("Illegal invocation");

    private T Css<T>(JsValue self) where T : class => (self as CssFace)?.Core as T ?? throw TypeError("Illegal invocation");

    // A value made once from the object: a list, a declaration, a media list.
    private JsValue Cached(JsValue self, string key, Func<JsValue> make)
    {
        var face = (CssFace)self;
        if (!face.Cache.TryGetValue(key, out var value))
            face.Cache[key] = value = make();
        return value;
    }

    private JsValue RuleListFace(CssRuleList list) =>
        new CssListFace(Engine, _cssRuleListPrototype, () => list.Length, index => CssFaceOf(list[index]));

    private JsValue MediaFace(MediaList media) => CssFaceOf(media);

    private JsValue StyleFace(CssStyleDeclaration declaration) => new StyleObject(Engine, StylePrototype, declaration);

    private ObjectInstance CssPrototype(string name, string? parent = null)
    {
        var prototype = new JsObject(Engine) { Prototype = parent is null ? Engine.Intrinsics.Object.PrototypeObject : _cssPrototypes[parent] };
        _cssPrototypes[name] = prototype;
        Tag(prototype, name);
        Define(Engine.Global, name, Js.Constructor(Engine, name, prototype, 0, (_, _, _) => throw TypeError($"Illegal constructor: {name}")));
        return prototype;
    }

    private JsValue RejectedOrResolved(Func<JsValue> action)
    {
        var settle = Engine.Evaluate("(function (value, fail) { return fail ? Promise.reject(value) : Promise.resolve(value); })");
        try
        {
            return settle.Call(JsValue.Undefined, [action(), JsBoolean.False]);
        }
        catch (JavaScriptException error)
        {
            return settle.Call(JsValue.Undefined, [error.Error, JsBoolean.True]);
        }
    }

    private void InstallCssom()
    {
        // The interfaces and what they inherit.
        _cssRulePrototype = CssPrototype("CSSRule");
        var ruleConstants = new[] { ("STYLE_RULE", 1), ("CHARSET_RULE", 2), ("IMPORT_RULE", 3), ("MEDIA_RULE", 4), ("FONT_FACE_RULE", 5), ("PAGE_RULE", 6), ("KEYFRAMES_RULE", 7), ("KEYFRAME_RULE", 8), ("NAMESPACE_RULE", 10), ("COUNTER_STYLE_RULE", 11), ("SUPPORTS_RULE", 12) };
        foreach (var (constant, value) in ruleConstants)
        {
            _cssRulePrototype.FastSetProperty(constant, new PropertyDescriptor(Js.Num(value), PropertyFlag.AllForbidden));
            if (Engine.Global.Get("CSSRule") is ObjectInstance constructor)
                constructor.FastSetProperty(constant, new PropertyDescriptor(Js.Num(value), PropertyFlag.AllForbidden));
        }

        var grouping = CssPrototype("CSSGroupingRule", "CSSRule");
        CssPrototype("CSSStyleRule", "CSSGroupingRule");
        CssPrototype("CSSMediaRule", "CSSGroupingRule");
        CssPrototype("CSSSupportsRule", "CSSGroupingRule");
        CssPrototype("CSSContainerRule", "CSSGroupingRule");
        CssPrototype("CSSLayerBlockRule", "CSSGroupingRule");
        foreach (var name in new[] { "CSSLayerStatementRule", "CSSImportRule", "CSSFontFaceRule", "CSSPageRule", "CSSNamespaceRule", "CSSKeyframesRule", "CSSKeyframeRule", "CSSCounterStyleRule", "CSSPropertyRule" })
            CssPrototype(name, "CSSRule");
        CssPrototype("CSSStyleSheet");
        _mediaListPrototype = CssPrototype("MediaList");
        _cssRuleListPrototype = CssPrototype("CSSRuleList");
        _styleSheetListPrototype = CssPrototype("StyleSheetList");

        // CSSRule
        var rule = _cssPrototypes["CSSRule"];
        Js.Accessor(Engine, rule, "type", self => Js.Num((int)Css<CssRule>(self).Type));
        Js.Accessor(Engine, rule, "cssText", self => Js.Str(Css<CssRule>(self).CssText), (_, _) => { });
        Js.Accessor(Engine, rule, "parentRule", self => CssFaceOf(Css<CssRule>(self).ParentRule));
        Js.Accessor(Engine, rule, "parentStyleSheet", self => CssFaceOf(Css<CssRule>(self).ParentStyleSheet));

        // Rules that hold rules
        Js.Accessor(Engine, grouping, "cssRules", self => Cached(self, "rules", () => RuleListFace(Css<CssGroupingRule>(self).CssRules)));
        Js.Method(Engine, grouping, "insertRule", 1, (self, args) =>
        {
            var text = Js.AsText(Js.Arg(args, 0));
            var index = args.Length > 1 ? (int)Math.Min(TypeConverter.ToUint32(args[1]), int.MaxValue) : 0;
            return Js.Num(Dom(() => Css<CssGroupingRule>(self).InsertRule(text, index)));
        });
        Js.Method(Engine, grouping, "deleteRule", 1, (self, args) =>
        {
            var index = (int)Math.Min(TypeConverter.ToUint32(Js.Arg(args, 0)), int.MaxValue);
            Dom(() => { Css<CssGroupingRule>(self).DeleteRule(index); return 0; });
            return JsValue.Undefined;
        });

        var style = _cssPrototypes["CSSStyleRule"];
        Js.Accessor(Engine, style, "selectorText", self => Js.Str(Css<CssStyleRule>(self).SelectorText), (self, value) => Css<CssStyleRule>(self).SelectorText = Js.AsText(value));
        Js.Accessor(Engine, style, "style", self => Cached(self, "style", () => StyleFace(Css<CssStyleRule>(self).Style)));
        Js.Accessor(Engine, style, "cssRules", self => Cached(self, "rules", () => RuleListFace(Css<CssStyleRule>(self).CssRules)));

        Js.Accessor(Engine, _cssPrototypes["CSSMediaRule"], "media", self => Cached(self, "media", () => MediaFace(Css<CssMediaRule>(self).Media)));
        Js.Accessor(Engine, _cssPrototypes["CSSMediaRule"], "conditionText", self => Js.Str(Css<CssMediaRule>(self).ConditionText));
        Js.Accessor(Engine, _cssPrototypes["CSSSupportsRule"], "conditionText", self => Js.Str(Css<CssSupportsRule>(self).ConditionText));
        Js.Accessor(Engine, _cssPrototypes["CSSContainerRule"], "containerName", self => Js.Str(Css<CssContainerRule>(self).ContainerName));
        Js.Accessor(Engine, _cssPrototypes["CSSContainerRule"], "containerQuery", self => Js.Str(Css<CssContainerRule>(self).ContainerQuery));
        Js.Accessor(Engine, _cssPrototypes["CSSContainerRule"], "conditionText", self => Js.Str(Css<CssContainerRule>(self).ContainerQuery));
        Js.Accessor(Engine, _cssPrototypes["CSSLayerBlockRule"], "name", self => Js.Str(Css<CssLayerBlockRule>(self).Name));
        Js.Accessor(Engine, _cssPrototypes["CSSLayerStatementRule"], "nameList", self => Js.Array(Engine, [.. Css<CssLayerStatementRule>(self).NameList.Select(name => Js.Str(name))]));
        Js.Accessor(Engine, _cssPrototypes["CSSImportRule"], "href", self => Js.Str(Css<CssImportRule>(self).Href));
        Js.Accessor(Engine, _cssPrototypes["CSSImportRule"], "media", self => Cached(self, "media", () => MediaFace(Css<CssImportRule>(self).Media)));
        Js.Accessor(Engine, _cssPrototypes["CSSImportRule"], "styleSheet", self => CssFaceOf(Css<CssImportRule>(self).StyleSheet));
        Js.Accessor(Engine, _cssPrototypes["CSSFontFaceRule"], "style", self => Cached(self, "style", () => StyleFace(Css<CssFontFaceRule>(self).Style)));
        Js.Accessor(Engine, _cssPrototypes["CSSPageRule"], "selectorText", self => Js.Str(Css<CssPageRule>(self).SelectorText));
        Js.Accessor(Engine, _cssPrototypes["CSSPageRule"], "style", self => Cached(self, "style", () => StyleFace(Css<CssPageRule>(self).Style)));
        Js.Accessor(Engine, _cssPrototypes["CSSNamespaceRule"], "namespaceURI", self => Js.Str(Css<CssNamespaceRule>(self).NamespaceUri));
        Js.Accessor(Engine, _cssPrototypes["CSSNamespaceRule"], "prefix", self => Js.Str(Css<CssNamespaceRule>(self).Prefix));
        Js.Accessor(Engine, _cssPrototypes["CSSCounterStyleRule"], "name", self => Js.Str(Css<CssCounterStyleRule>(self).Name));
        Js.Accessor(Engine, _cssPrototypes["CSSCounterStyleRule"], "style", self => Cached(self, "style", () => StyleFace(Css<CssCounterStyleRule>(self).Style)));
        Js.Accessor(Engine, _cssPrototypes["CSSPropertyRule"], "name", self => Js.Str(Css<CssPropertyRule>(self).Name));
        Js.Accessor(Engine, _cssPrototypes["CSSPropertyRule"], "syntax", self => Js.Str(Css<CssPropertyRule>(self).Syntax));
        Js.Accessor(Engine, _cssPrototypes["CSSPropertyRule"], "inherits", self => Js.Bool(Css<CssPropertyRule>(self).Inherits));
        Js.Accessor(Engine, _cssPrototypes["CSSPropertyRule"], "initialValue", self => Css<CssPropertyRule>(self).InitialValue is { } value ? Js.Str(value) : JsValue.Null);

        var keyframes = _cssPrototypes["CSSKeyframesRule"];
        Js.Accessor(Engine, keyframes, "name", self => Js.Str(Css<CssKeyframesRule>(self).Name), (self, value) => Css<CssKeyframesRule>(self).Name = Js.AsText(value));
        Js.Accessor(Engine, keyframes, "cssRules", self => Cached(self, "rules", () => RuleListFace(Css<CssKeyframesRule>(self).CssRules)));
        Js.Method(Engine, keyframes, "appendRule", 1, (self, args) => { Css<CssKeyframesRule>(self).AppendRule(Js.AsText(Js.Arg(args, 0))); return JsValue.Undefined; });
        Js.Method(Engine, keyframes, "deleteRule", 1, (self, args) => { Css<CssKeyframesRule>(self).DeleteRule(Js.AsText(Js.Arg(args, 0))); return JsValue.Undefined; });
        Js.Method(Engine, keyframes, "findRule", 1, (self, args) => CssFaceOf(Css<CssKeyframesRule>(self).FindRule(Js.AsText(Js.Arg(args, 0)))));
        Js.Accessor(Engine, _cssPrototypes["CSSKeyframeRule"], "keyText", self => Js.Str(Css<CssKeyframeRule>(self).KeyText));
        Js.Accessor(Engine, _cssPrototypes["CSSKeyframeRule"], "style", self => Cached(self, "style", () => StyleFace(Css<CssKeyframeRule>(self).Style)));

        // MediaList
        var media = _mediaListPrototype;
        Js.Accessor(Engine, media, "mediaText", self => Js.Str(Css<MediaList>(self).MediaText), (self, value) => Css<MediaList>(self).MediaText = Js.IsNullish(value) ? string.Empty : Js.AsText(value));
        Js.Accessor(Engine, media, "length", self => Js.Num(Css<MediaList>(self).Length));
        Js.Method(Engine, media, "item", 1, (self, args) => Css<MediaList>(self).Item((int)Math.Min(TypeConverter.ToUint32(Js.Arg(args, 0)), int.MaxValue)) is { } item ? Js.Str(item) : JsValue.Null);
        Js.Method(Engine, media, "appendMedium", 1, (self, args) => { Css<MediaList>(self).AppendMedium(Js.AsText(Js.Arg(args, 0))); return JsValue.Undefined; });
        Js.Method(Engine, media, "deleteMedium", 1, (self, args) => { Css<MediaList>(self).DeleteMedium(Js.AsText(Js.Arg(args, 0))); return JsValue.Undefined; });
        Js.Method(Engine, media, "toString", 0, (self, _) => Js.Str(Css<MediaList>(self).MediaText));

        // The lists
        foreach (var list in new[] { _cssRuleListPrototype, _styleSheetListPrototype })
        {
            Js.Accessor(Engine, list, "length", self => Js.Num(((CssListFace)self).Count));
            Js.Method(Engine, list, "item", 1, (self, args) =>
            {
                var face = (CssListFace)self;
                var index = TypeConverter.ToNumber(Js.Arg(args, 0));
                return index >= 0 && index < face.Count ? face.At((int)index) : JsValue.Null;
            });
            list.FastSetProperty(GlobalSymbolRegistry.Iterator, new PropertyDescriptor(Js.Function(Engine, "values", 0, (self, _) =>
            {
                var face = (CssListFace)self;
                var array = (ObjectInstance)Js.Array(Engine, [.. Enumerable.Range(0, face.Count).Select(face.At)]);
                return array.Get(GlobalSymbolRegistry.Iterator).Call(array, []);
            }), PropertyFlag.Writable | PropertyFlag.Configurable));
        }

        // CSSStyleSheet
        var sheet = _cssPrototypes["CSSStyleSheet"];
        Define(Engine.Global, "CSSStyleSheet", Js.Constructor(Engine, "CSSStyleSheet", sheet, 0, (self, args, _) =>
        {
            var init = Js.Arg(args, 0);
            var options = new CssStyleSheetInit();
            if (init is ObjectInstance bag)
            {
                var mediaValue = bag.Get("media");
                options = new CssStyleSheetInit
                {
                    Media = mediaValue.IsUndefined() ? string.Empty : mediaValue is CssFace { Core: MediaList list } ? list.MediaText : Js.AsText(mediaValue),
                    Disabled = TypeConverter.ToBoolean(bag.Get("disabled")),
                };
            }

            return CssFaceOf(new CssStyleSheet(options));
        }));
        Js.Accessor(Engine, sheet, "type", self => Js.Str(Css<CssStyleSheet>(self).Type));
        Js.Accessor(Engine, sheet, "href", self => Css<CssStyleSheet>(self).Href is { } href ? Js.Str(href) : JsValue.Null);
        Js.Accessor(Engine, sheet, "title", self => Css<CssStyleSheet>(self).Title is { } title ? Js.Str(title) : JsValue.Null);
        Js.Accessor(Engine, sheet, "ownerNode", self => Css<CssStyleSheet>(self).OwnerNode is { } owner && AsNode(owner) is { } node ? Wrap(node) : JsValue.Null);
        Js.Accessor(Engine, sheet, "parentStyleSheet", _ => JsValue.Null);
        Js.Accessor(Engine, sheet, "ownerRule", _ => JsValue.Null);
        Js.Accessor(Engine, sheet, "media", self => Cached(self, "media", () => MediaFace(Css<CssStyleSheet>(self).Media)));
        Js.Accessor(Engine, sheet, "disabled", self => Js.Bool(Css<CssStyleSheet>(self).Disabled), (self, value) => Css<CssStyleSheet>(self).Disabled = TypeConverter.ToBoolean(value));
        Js.Accessor(Engine, sheet, "cssRules", self => Cached(self, "rules", () => RuleListFace(Css<CssStyleSheet>(self).CssRules)));
        Js.Accessor(Engine, sheet, "rules", self => Cached(self, "rules", () => RuleListFace(Css<CssStyleSheet>(self).CssRules)));
        Js.Method(Engine, sheet, "insertRule", 1, (self, args) =>
        {
            var text = Js.AsText(Js.Arg(args, 0));
            var index = args.Length > 1 ? (int)Math.Min(TypeConverter.ToUint32(args[1]), int.MaxValue) : 0;
            return Js.Num(Dom(() => Css<CssStyleSheet>(self).InsertRule(text, index)));
        });
        Js.Method(Engine, sheet, "deleteRule", 1, (self, args) =>
        {
            var index = (int)Math.Min(TypeConverter.ToUint32(Js.Arg(args, 0)), int.MaxValue);
            Dom(() => { Css<CssStyleSheet>(self).DeleteRule(index); return 0; });
            return JsValue.Undefined;
        });
        Js.Method(Engine, sheet, "replaceSync", 1, (self, args) =>
        {
            var text = Js.AsText(Js.Arg(args, 0));
            Dom(() => { Css<CssStyleSheet>(self).ReplaceSync(text); return 0; });
            return JsValue.Undefined;
        });
        Js.Method(Engine, sheet, "replace", 1, (self, args) =>
        {
            var text = Js.AsText(Js.Arg(args, 0));
            return RejectedOrResolved(() =>
            {
                Dom(() => Css<CssStyleSheet>(self).Replace(text));
                return self;
            });
        });

        // The lists of sheets, on the document and on a shadow root, and the sheet of a style element.
        void InstallAdopted(ObjectInstance owner)
        {
            Js.Accessor(Engine, owner, "adoptedStyleSheets", self => Js.Array(Engine, [.. AdoptedOf(Sn(self)).Select(CssFaceOf)]), (self, value) =>
            {
                var list = new List<CssStyleSheet>();
                if (value is not ObjectInstance array)
                    throw TypeError("Failed to set the 'adoptedStyleSheets' property: The provided value is not a sequence.");

                var count = (int)TypeConverter.ToNumber(array.Get("length"));
                for (var i = 0; i < count; i++)
                {
                    list.Add(array.Get(i.ToString(System.Globalization.CultureInfo.InvariantCulture)) is CssFace { Core: CssStyleSheet sheet }
                        ? sheet
                        : throw TypeError("Failed to set the 'adoptedStyleSheets' property: Failed to convert value to 'CSSStyleSheet'."));
                }

                Dom(() => { SetAdopted(Sn(self), list); return 0; });
            });
            Js.Accessor(Engine, owner, "styleSheets", self =>
            {
                var cache = _nodeCache.GetOrCreateValue(Node(self));
                if (!cache.TryGetValue("sheets", out var list))
                    cache["sheets"] = list = StyleSheetsFace(Sn(self));
                return list;
            });
        }

        InstallAdopted(DocumentPrototype);
        InstallAdopted(ShadowRootPrototype);
    }

    // The per-object cache of a node's own faces (its sheet list).
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<NodeObject, Dictionary<string, JsValue>> _nodeCache = new();

    private JsValue StyleSheetsFace(DomNode owner) =>
        new CssListFace(Engine, _styleSheetListPrototype, () => SheetsOf(owner).Count, index => CssFaceOf(SheetsOf(owner)[index]));

    // The style sheets of a document or shadow root's own style elements.
    private static IReadOnlyList<CssStyleSheet> SheetsOf(DomNode owner) => owner switch
    {
        DomDocument document => document.StyleSheets.ToList(),
        DomShadowRoot shadow => shadow.StyleSheets.ToList(),
        _ => [],
    };

    // The constructed style sheets adopted onto a document or shadow root.
    private static IReadOnlyList<CssStyleSheet> AdoptedOf(DomNode owner) => owner switch
    {
        DomDocument document => document.AdoptedStyleSheets,
        DomShadowRoot shadow => shadow.AdoptedStyleSheets,
        _ => [],
    };

    private static void SetAdopted(DomNode owner, IReadOnlyList<CssStyleSheet> sheets)
    {
        if (owner is DomDocument document)
            document.AdoptedStyleSheets = sheets;
        else if (owner is DomShadowRoot shadow)
            shadow.AdoptedStyleSheets = sheets;
    }
}
