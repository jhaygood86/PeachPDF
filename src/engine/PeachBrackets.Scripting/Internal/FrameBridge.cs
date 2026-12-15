using Jint;
using Jint.Native;
using Jint.Native.Function;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Descriptors;
using System;
using System.Collections.Generic;
using System.Linq;

namespace PeachBrackets.Scripting.Internal;

/// <summary>
/// An object of one engine as another engine sees it (an iframe's window to its page, the page's window to the iframe): reads, writes and calls go to the engine that owns it, and what
/// comes back is converted the same way. Primitives cross as they are, a DOM node is the same node (the DOM is shared) wrapped for the engine that asks, a function is a function
/// of the caller's engine that calls through, and any other object is another bridge. Nothing is copied, so a frame's script and its page see one another's variables.
/// </summary>
internal sealed class BridgeObject : ObjectInstance
{
    public BridgeObject(ScriptRuntime home, ScriptRuntime owner, ObjectInstance target) : base(home.Engine)
    {
        Home = home;
        Owner = owner;
        Target = target;
    }

    /// <summary>The runtime whose engine sees this object.</summary>
    public ScriptRuntime Home { get; }

    /// <summary>The runtime that owns the real object.</summary>
    public ScriptRuntime Owner { get; }

    /// <summary>The real object.</summary>
    public ObjectInstance Target { get; }

    private static string? KeyOf(JsValue property) => property.IsSymbol() ? null : property.ToString();

    public override JsValue Get(JsValue property, JsValue receiver)
    {
        var key = KeyOf(property);
        if (key is null)
            return JsValue.Undefined;

        // A message posted through a window is the sender's: it is encoded and checked in the sender's engine, so the window's own postMessage is not the one a bridge hands out.
        if (key == "postMessage" && ReferenceEquals(Target, Owner.Engine.Global))
            return Home.PostMessageTo(Owner);

        try
        {
            return ScriptRuntime.CrossConvert(Owner.Read(Target, key), Owner, Home);
        }
        catch (JavaScriptException error)
        {
            throw ScriptRuntime.CrossThrow(error, Owner, Home);
        }
    }

    public override bool Set(JsValue property, JsValue value, JsValue receiver)
    {
        var key = KeyOf(property);
        if (key is null)
            return false;

        try
        {
            return Owner.Write(Target, key, ScriptRuntime.CrossConvert(value, Home, Owner));
        }
        catch (JavaScriptException error)
        {
            throw ScriptRuntime.CrossThrow(error, Owner, Home);
        }
    }

    public override bool HasProperty(JsValue property) => KeyOf(property) is { } key && Owner.Has(Target, key);

    public override PropertyDescriptor GetOwnProperty(JsValue property)
    {
        if (KeyOf(property) is not { } key || !Owner.Has(Target, key))
            return PropertyDescriptor.Undefined;

        return new PropertyDescriptor(Get(property, this), PropertyFlag.ConfigurableEnumerableWritable);
    }

    public override List<JsValue> GetOwnPropertyKeys(Types types = Types.String | Types.Symbol) =>
        types.HasFlag(Types.String) ? Owner.KeysOf(Target) : [];

    public override bool Delete(JsValue property) => KeyOf(property) is { } key && Owner.Remove(Target, key);
}

internal sealed partial class ScriptRuntime
{
    private readonly Dictionary<ObjectInstance, ObjectInstance> _bridges = [];

    /// <summary>Hands a value from one runtime's engine to another's.</summary>
    internal static JsValue CrossConvert(JsValue value, ScriptRuntime from, ScriptRuntime to)
    {
        if (ReferenceEquals(from, to) || value is not ObjectInstance source)
            return value;

        if (source is BridgeObject bridge)
        {
            if (ReferenceEquals(bridge.Owner, to))
                return bridge.Target;

            source = bridge.Target;
            from = bridge.Owner;
        }
        else if (source is NodeObject node)
        {
            return to.Wrap(node.Node);
        }

        if (to._bridges.TryGetValue(source, out var existing))
            return existing;

        ObjectInstance made;
        if (source is Function function)
        {
            var owner = from;
            made = (ObjectInstance)Js.Function(to.Engine, function.Get("name").ToString(), (int)TypeConverter.ToNumber(function.Get("length")), (self, args) =>
            {
                try
                {
                    var result = owner.Engine.Call(function, CrossConvert(self, to, owner), [.. args.Select(a => CrossConvert(a, to, owner))]);
                    return CrossConvert(result, owner, to);
                }
                catch (JavaScriptException error)
                {
                    throw CrossThrow(error, owner, to);
                }
            });
        }
        else
        {
            made = new BridgeObject(to, from, source);
        }

        return to._bridges[source] = made;
    }

    /// <summary>
    /// What one runtime threw, as another sees it: the same value, bridged like any other, so its <c>name</c> is kept and its constructor is the one the other
    /// reads from the thrower's window (a frame's <c>DOMException</c> is not the page's).
    /// </summary>
    internal static JavaScriptException CrossThrow(JavaScriptException error, ScriptRuntime from, ScriptRuntime to) => new(CrossConvert(error.Error, from, to));

    internal JsValue Read(ObjectInstance target, string key) => target.Get(key);

    internal bool Write(ObjectInstance target, string key, JsValue value) => target.Set(key, value);

    internal bool Has(ObjectInstance target, string key) => target.HasProperty(key);

    internal bool Remove(ObjectInstance target, string key) => target.Delete(key);

    internal List<JsValue> KeysOf(ObjectInstance target) => target.GetOwnPropertyKeys(Types.String);
}
