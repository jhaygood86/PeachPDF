using System.Collections.Generic;

namespace PeachBrackets;

/// <summary>One iframe of an <see cref="HtmlDocument"/> and what it shows (<see cref="HtmlDocument.Frames"/>).</summary>
/// <param name="Source">What the frame was loaded from: <c>src</c>, <c>srcdoc</c>, <c>live</c> (the document a script holds for it, laid out as the scripts have it), <c>skipped</c> (it named something that is not shown: an ancestor, a frame nested too deep, a size too small) or <c>none</c> (it names nothing).</param>
/// <param name="Address">The address of the frame's document, or null when it has none.</param>
/// <param name="WidthPoints">The width of the frame's content box, in points.</param>
/// <param name="HeightPoints">The height of the frame's content box, in points.</param>
/// <param name="Loaded">Whether a document was loaded and laid out for the frame.</param>
/// <param name="TextRuns">How many runs of text the frame's page has, or -1 when <see cref="HtmlDocumentOptions.RecordTextRuns"/> is off.</param>
/// <param name="Children">The frames inside the frame's page.</param>
public sealed record DocumentFrame(string Source, string? Address, double WidthPoints, double HeightPoints, bool Loaded, int TextRuns, IReadOnlyList<DocumentFrame> Children);
