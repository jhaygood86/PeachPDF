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
}
