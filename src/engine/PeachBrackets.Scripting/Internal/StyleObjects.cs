using Jint;
using Jint.Native;
using Jint.Native.Object;
using PeachBrackets.ScriptHosting;
using System;
using System.Collections.Generic;
using System.Text;

namespace PeachBrackets.Scripting.Internal;

/// <summary>An element's <c>style</c> (or a computed style) as a script sees it: the face of the DOM's own declaration, with property access by camel-case name and by CSS name.</summary>
internal sealed class StyleObject : ObjectInstance
{
    public StyleObject(Engine engine, ObjectInstance prototype, PeachBrackets.Dom.CssStyleDeclaration core) : base(engine)
    {
        Prototype = prototype;
        Core = core;
    }

    public PeachBrackets.Dom.CssStyleDeclaration Core { get; }

    public bool ReadOnly => Core.IsReadOnly;

    public int Length => Core.Length;

    public string NameAt(int index) => Core.Item(index);

    public string CssText
    {
        get => Core.CssText;
        set => Core.CssText = value;
    }

    public string GetValue(string name) => Core.GetPropertyValue(name);

    public string GetPriority(string name) => Core.GetPropertyPriority(name);

    public void SetValue(string name, string value, string priority) => Core.SetProperty(name, value, priority);

    public string RemoveValue(string name) => Core.RemoveProperty(name);

    /// <summary>Turns <c>backgroundColor</c> into <c>background-color</c>, <c>cssFloat</c> into <c>float</c> and <c>webkitFoo</c> into <c>-webkit-foo</c>.</summary>
    public static string ToCssName(string key) => PeachBrackets.Dom.CssStyleDeclaration.ToCssName(key);
}
