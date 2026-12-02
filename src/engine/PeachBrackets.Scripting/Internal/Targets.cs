using Jint;
using Jint.Native;
using Jint.Native.Object;
using PeachBrackets.Dom;
using PeachBrackets.ScriptHosting;
using System;
using System.Collections.Generic;

namespace PeachBrackets.Scripting.Internal;

/// <summary>The name an element has in a namespace.</summary>
internal sealed record ElementNamespace(string? Namespace, string? Prefix, string LocalName);

/// <summary>An object events can be sent to: a node, the document or the window.</summary>
internal class TargetObject : ObjectInstance
{
    public TargetObject(Engine engine, ObjectInstance prototype, EventTarget core) : base(engine)
    {
        Prototype = prototype;
        Core = core;
    }

    /// <summary>The DOM's event target that holds the listeners and sends the events.</summary>
    public EventTarget Core { get; }

    /// <summary>The <c>on&lt;type&gt;</c> handlers a script assigned, by event type.</summary>
    public Dictionary<string, JsValue> Handlers { get; } = [];
}

/// <summary>A node of the document, as a script sees it.</summary>
internal sealed class NodeObject : TargetObject
{
    public NodeObject(ScriptRuntime runtime, DomNode node, ObjectInstance prototype) : base(runtime.Engine, prototype, node)
    {
        Node = node;
    }

    public DomNode Node { get; }

    /// <summary>The node as an element, for the operations only an element has.</summary>
    public DomElement Element => Node as DomElement ?? throw new InvalidOperationException("The node is not an element.");

    /// <summary>The element's <c>classList</c> and <c>style</c> objects, made when first read so the same object comes back each time.</summary>
    public ObjectInstance? ClassList { get; set; }

    public Dictionary<string, ObjectInstance>? TokenLists { get; set; }

    public ObjectInstance? Style { get; set; }

    /// <summary>The namespace, prefix and local name of an element, which the DOM holds; null for a node that is not one.</summary>
    public ElementNamespace? NamespaceInfo => Node is DomElement element ? new ElementNamespace(element.NamespaceURI, element.Prefix, element.LocalName) : null;

    /// <summary>The node's <c>childNodes</c> and <c>children</c> lists, made when first read: each is one object for the life of the node.</summary>
    public JsValue? ChildNodesList { get; set; }

    public JsValue? ChildrenList { get; set; }

    /// <summary>The element's <c>attributes</c> object.</summary>
    public ObjectInstance? AttributeMap { get; set; }

    /// <summary>The functions the element's <c>on&lt;type&gt;</c> attributes compiled to, by event type and the code they came from.</summary>
    public Dictionary<string, (string Code, JsValue Function)> AttributeHandlers { get; } = [];
}

/// <summary>The window: the global object's face and the last stop of an event's way out.</summary>
internal sealed class WindowObject(Engine engine, ObjectInstance prototype, EventTarget core) : TargetObject(engine, prototype, core);

/// <summary>An event, as a script sees it: the face of a DOM event, which holds what the dispatch needs.</summary>
internal sealed class EventObject : ObjectInstance
{
    public EventObject(Engine engine, ObjectInstance prototype, Event core) : base(engine)
    {
        Prototype = prototype;
        Core = core;
    }

    public Event Core { get; }

    /// <summary>Whether the runtime, which stands for the user agent, made the event (input, a load): it is dispatched as a trusted event. A script's own events never are.</summary>
    public bool Trusted { get; set; }

    public string EventType => Core.Type;

    public bool Bubbles => Core.Bubbles;

    public bool Cancelable => Core.Cancelable;

    public bool Composed => Core.Composed;

    public bool DefaultPrevented => Core.DefaultPrevented;

    public bool IsTrusted => Core.IsTrusted;

    public double TimeStamp => Core.TimeStamp;

    public int Phase => (int)Core.Phase;

    public bool Dispatching => Core.IsDispatching;
}
