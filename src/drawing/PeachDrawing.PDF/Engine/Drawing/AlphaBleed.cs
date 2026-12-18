using System;

namespace PeachDrawing.PDF.Engine.Drawing;

/// <summary>
/// Gives the pixels a soft mask hides the color of their visible neighbors. A PDF viewer that filters an image samples the
/// color and the <c>/SMask</c> separately, without premultiplying, so whatever is stored under a fully transparent pixel
/// (usually black) is mixed into the visible edge beside it. Nothing visible changes: only pixels with alpha 0 are written.
/// Skia's PDF backend does the same (<c>get_neighbor_avg_color</c>).
/// </summary>
internal static class AlphaBleed
{
    /// <summary>
    /// Replaces the color of every alpha-0 pixel that touches a non-transparent one with the average color of those
    /// neighbors. Others keep their color.
    /// </summary>
    /// <param name="color">Top-down color samples, <paramref name="channels"/> bytes per pixel, updated in place.</param>
    /// <param name="alpha">One byte per pixel.</param>
    /// <param name="width">Width in pixels.</param>
    /// <param name="height">Height in pixels.</param>
    /// <param name="channels">1 (gray) or 3 (RGB).</param>
    /// <returns>Whether any sample changed.</returns>
    public static bool Apply(Span<byte> color, ReadOnlySpan<byte> alpha, int width, int height, int channels)
    {
        bool changed = false;
        Span<int> sums = stackalloc int[3];

        // Reading only alpha > 0 pixels and writing only alpha == 0 ones is what makes doing this in place safe.
        for (int y = 0; y < height; y++)
        {
            var row = alpha.Slice(y * width, width);

            for (int x = 0; x < width; x++)
            {
                if (row[x] != 0) continue;

                sums.Clear();
                int count = 0;

                for (int ny = Math.Max(y - 1, 0); ny <= Math.Min(y + 1, height - 1); ny++)
                {
                    for (int nx = Math.Max(x - 1, 0); nx <= Math.Min(x + 1, width - 1); nx++)
                    {
                        int neighbor = ny * width + nx;
                        if (alpha[neighbor] == 0) continue;

                        for (int c = 0; c < channels; c++)
                            sums[c] += color[neighbor * channels + c];
                        count++;
                    }
                }

                if (count == 0) continue;

                int offset = (y * width + x) * channels;
                for (int c = 0; c < channels; c++)
                {
                    var value = (byte)((sums[c] + count / 2) / count);
                    changed |= color[offset + c] != value;
                    color[offset + c] = value;
                }
            }
        }

        return changed;
    }

    /// <summary>
    /// <see cref="Apply"/> for one row, reading its neighbors from the rows above and below instead of a whole plane, so a
    /// caller that streams rows needs a window of three. Only alpha-0 samples are written and only alpha &gt; 0 ones read,
    /// so the rows can all be the originals and the result matches <see cref="Apply"/> exactly.
    /// </summary>
    /// <param name="alphaAbove">Alpha of the row above, or empty for the first row.</param>
    /// <param name="alphaRow">Alpha of the row itself.</param>
    /// <param name="alphaBelow">Alpha of the row below, or empty for the last row.</param>
    /// <param name="colorAbove">Color of the row above (read only where its alpha is above 0).</param>
    /// <param name="colorRow">Color of the row itself.</param>
    /// <param name="colorBelow">Color of the row below.</param>
    /// <param name="output">Receives the row's color; it must already hold a copy of <paramref name="colorRow"/>.</param>
    /// <param name="width">Width in pixels.</param>
    /// <param name="channels">1 (gray) or 3 (RGB).</param>
    /// <returns>Whether any sample changed.</returns>
    public static bool ApplyRow(ReadOnlySpan<byte> alphaAbove, ReadOnlySpan<byte> alphaRow, ReadOnlySpan<byte> alphaBelow,
        ReadOnlySpan<byte> colorAbove, ReadOnlySpan<byte> colorRow, ReadOnlySpan<byte> colorBelow,
        Span<byte> output, int width, int channels)
    {
        // Nothing to give a color to: the common case for a surface with soft edges only inside.
        if (!alphaRow.Contains((byte)0))
            return false;

        bool changed = false;
        Span<int> sums = stackalloc int[3];

        for (int x = 0; x < width; x++)
        {
            if (alphaRow[x] != 0) continue;

            sums.Clear();
            int count = 0;
            int x0 = Math.Max(x - 1, 0), x1 = Math.Min(x + 1, width - 1);

            for (int nx = x0; nx <= x1; nx++)
            {
                if (!alphaAbove.IsEmpty && alphaAbove[nx] != 0) { Add(sums, colorAbove, nx, channels); count++; }
                if (alphaRow[nx] != 0) { Add(sums, colorRow, nx, channels); count++; }
                if (!alphaBelow.IsEmpty && alphaBelow[nx] != 0) { Add(sums, colorBelow, nx, channels); count++; }
            }

            if (count == 0) continue;

            int offset = x * channels;
            for (int c = 0; c < channels; c++)
            {
                var value = (byte)((sums[c] + count / 2) / count);
                changed |= output[offset + c] != value;
                output[offset + c] = value;
            }
        }

        return changed;
    }

    private static void Add(Span<int> sums, ReadOnlySpan<byte> color, int pixel, int channels)
    {
        for (int c = 0; c < channels; c++)
            sums[c] += color[pixel * channels + c];
    }
}
