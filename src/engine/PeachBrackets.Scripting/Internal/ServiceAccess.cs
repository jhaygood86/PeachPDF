using PeachBrackets.ScriptHosting;
using System;
using System.Collections.Generic;

namespace PeachBrackets.Scripting.Internal;

/// <summary>
/// The layout reads and canvas registrations of <see cref="ScriptHostServices"/> for a node a script handed over: they are about elements, so a node of another kind is a
/// script's mistake (reported as one) and the binding does not have to check each time.
/// </summary>
internal static class ServiceAccess
{
    private static DomElement ElementOf(DomNode node) => node as DomElement ?? throw new InvalidOperationException("The node is not an element.");

    extension(ScriptHostServices services)
    {
        public ScriptBox? GetLayoutBox(DomNode element) => services.GetLayoutBox(ElementOf(element));

        public (ScriptBox Box, ScriptBox Transformed)? GetBoundingBoxes(DomNode element) => services.GetBoundingBoxes(ElementOf(element));

        public ScriptElementPicture? RenderElement(DomNode element) => services.RenderElement(ElementOf(element));

        public IReadOnlyList<ScriptBox> GetTextRects(DomNode element, int from, int to) => services.GetTextRects(ElementOf(element), from, to);

        public string? GetComputedValue(DomNode element, string property) => services.GetComputedValue(ElementOf(element), property);

        public void SetCanvasPainting(DomNode canvas, ScriptCanvasPainting? painting) => services.SetCanvasPainting(ElementOf(canvas), painting);

        public void SetPlaceholderSize(DomNode canvas, double width, double height) => services.SetPlaceholderSize(ElementOf(canvas), width, height);

        public int OrdinalOf(DomNode element) => services.OrdinalOf(ElementOf(element));

        public bool TryParseColor(string css, DomNode? element, out PeachDrawing.Core.PaintColor color) =>
            services.TryParseColor(css, element is null ? null : ElementOf(element), out color);

        public bool TryParseColor(string css, DomNode? element, out PeachDrawing.Core.PaintColor color, out string? serialized) =>
            services.TryParseColor(css, element is null ? null : ElementOf(element), out color, out serialized);
    }
}
