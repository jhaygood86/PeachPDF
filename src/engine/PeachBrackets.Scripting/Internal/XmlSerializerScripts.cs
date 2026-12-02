namespace PeachBrackets.Scripting.Internal;

/// <summary>
/// <c>XMLSerializer</c>: the face of the DOM's own serializer (<see cref="PeachBrackets.Dom.XmlSerializer"/>). A fragment of
/// <see cref="WebPlatformScripts.Bundle"/> put where <see cref="WebPlatformScripts.XmlSerializerMarker"/> stands.
/// </summary>
internal static class XmlSerializerScripts
{
    public const string Source = """
            // ---------------------------------------------------------------- XMLSerializer
            function XMLSerializer() {
                if (new.target === undefined) throw new TypeError("Failed to construct 'XMLSerializer': Please use the 'new' operator, this DOM object constructor cannot be called as a function.");
            }
            method(XMLSerializer.prototype, "serializeToString", function serializeToString(root) {
                if (arguments.length < 1) throw new TypeError("Failed to execute 'serializeToString' on 'XMLSerializer': 1 argument required, but only 0 present.");
                if (!(root instanceof Node)) throw new TypeError("Failed to execute 'serializeToString' on 'XMLSerializer': parameter 1 is not of type 'Node'.");
                return net.serializeXml(root);
            });
            tag(XMLSerializer, "XMLSerializer");

        """;
}
