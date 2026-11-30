using Jint;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Descriptors;
using PeachBrackets.Dom;
using PeachBrackets.ScriptHosting;
using System;

namespace PeachBrackets.Scripting.Internal;

/// <summary>A <c>TreeWalker</c> or <c>NodeIterator</c> as the traversal interfaces written in script hold it: the DOM's own object, and the document its nodes come from.</summary>
internal sealed class TraversalHandle(Engine engine, object core, ScriptDocument owner) : ObjectInstance(engine)
{
    public object Core { get; } = core;

    public ScriptDocument Owner { get; } = owner;
}

internal sealed partial class ScriptRuntime
{
    // The natives the script of the traversal interfaces calls: it keeps the root, the bits and the filter a page reads, and the DOM walks.
    private ObjectInstance InstallTraversalNatives()
    {
        var native = Js.NewObject(Engine);

        TraversalHandle Make(bool walker, JsValue[] args)
        {
            var root = RangeNodeArg(args, 0);
            var show = (NodeFilterShow)TypeConverter.ToUint32(Js.Arg(args, 1));
            var filter = Js.Arg(args, 2);
            var owner = root.OwnerDocument;
            NodeFilter? core = null;
            if (filter is ObjectInstance callback)
            {
                core = node =>
                {
                    var wrapped = owner.ScriptNodeOf(node);
                    var argument = wrapped is null ? JsValue.Null : Wrap(wrapped);
                    var result = callback is Jint.Native.Function.Function function
                        ? function.Call(JsValue.Undefined, [argument])
                        : Engine.Invoke(callback.Get("acceptNode"), callback, [argument]);
                    return (NodeFilterResult)TypeConverter.ToUint32(result);
                };
            }

            return walker
                ? new TraversalHandle(Engine, owner.CreateTreeWalker(root, show, core), owner)
                : new TraversalHandle(Engine, owner.CreateNodeIterator(root, show, core), owner);
        }

        JsValue Node(TraversalHandle handle, Node? node) =>
            node is null ? JsValue.Null : handle.Owner.ScriptNodeOf(node) is { } wrapped ? Wrap(wrapped) : JsValue.Null;

        TraversalHandle Handle(JsValue value) => value as TraversalHandle ?? throw TypeError("Illegal invocation");

        Js.Method(Engine, native, "walker", 3, (_, args) => Make(walker: true, args));
        Js.Method(Engine, native, "iterator", 3, (_, args) => Make(walker: false, args));
        Js.Method(Engine, native, "step", 2, (_, args) =>
        {
            var handle = Handle(Js.Arg(args, 0));
            return Dom(() =>
            {
                var name = Js.AsText(Js.Arg(args, 1));
                if (handle.Core is TreeWalker walker)
                {
                    return Node(handle, name switch
                    {
                        "parentNode" => walker.ParentNode(),
                        "firstChild" => walker.FirstChild(),
                        "lastChild" => walker.LastChild(),
                        "previousSibling" => walker.PreviousSibling(),
                        "nextSibling" => walker.NextSibling(),
                        "previousNode" => walker.PreviousNode(),
                        _ => walker.NextNode(),
                    });
                }

                var iterator = (NodeIterator)handle.Core;
                return Node(handle, name == "nextNode" ? iterator.NextNode() : iterator.PreviousNode());
            });
        });
        Js.Method(Engine, native, "current", 1, (_, args) =>
        {
            var handle = Handle(Js.Arg(args, 0));
            return handle.Core is TreeWalker walker ? Node(handle, walker.CurrentNode) : Node(handle, ((NodeIterator)handle.Core).ReferenceNode);
        });
        Js.Method(Engine, native, "setCurrent", 2, (_, args) =>
        {
            var handle = Handle(Js.Arg(args, 0));
            ((TreeWalker)handle.Core).CurrentNode = RangeNodeArg(args, 1).AsDomNode;
            return JsValue.Undefined;
        });
        Js.Method(Engine, native, "before", 1, (_, args) => Js.Bool(((NodeIterator)Handle(Js.Arg(args, 0)).Core).PointerBeforeReferenceNode));
        return native;
    }
}
