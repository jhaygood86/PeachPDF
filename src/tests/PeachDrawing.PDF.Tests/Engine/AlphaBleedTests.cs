using PeachDrawing.Core;
using PeachDrawing.PDF.Engine.Drawing;
using PeachImage;
using PeachImage.Formats.Png;
using PeachPDF.Tests.TestSupport;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace PeachDrawing.PDF.Tests.Engine;

/// <summary>
/// A viewer filters an image's color and soft mask separately, so what is stored under fully transparent pixels has to look
/// like the visible pixels beside them.
/// </summary>
public class AlphaBleedTests
{
    private const int Size = 12;

    [Fact]
    public void ATransparentPixelTakesTheAverageOfItsVisibleNeighbors()
    {
        byte[] color = [10, 20, 30, 0, 0, 0, 30, 40, 51];
        byte[] alpha = [255, 0, 1];

        Assert.True(AlphaBleed.Apply(color, alpha, 3, 1, 3));

        Assert.Equal([10, 20, 30, 20, 30, 41, 30, 40, 51], color);
    }

    [Fact]
    public void APixelWithNoVisibleNeighborKeepsItsColor()
    {
        byte[] color = [200, 7, 8, 9];
        byte[] alpha = [255, 0, 0, 0];

        Assert.True(AlphaBleed.Apply(color, alpha, 4, 1, 1));

        Assert.Equal([200, 200, 8, 9], color);
    }

    [Fact]
    public void NothingToChangeIsReported()
    {
        byte[] color = [5, 5, 5, 5];

        Assert.False(AlphaBleed.Apply(color, [255, 0, 255, 255], 2, 2, 1));
        Assert.False(AlphaBleed.Apply(color, [0, 0, 0, 0], 2, 2, 1));
        Assert.Equal([5, 5, 5, 5], color);
    }

    // The repro: opaque white, a transparent black 1px border and a half-transparent white ring inside it.
    private static (byte Gray, byte Alpha) Frame(int x, int y)
    {
        var ring = Math.Min(Math.Min(x, y), Math.Min(Size - 1 - x, Size - 1 - y));
        return ring switch { 0 => (0, 0), 1 => (255, 128), _ => (255, 255) };
    }

    [Fact]
    public void ATruecolorAlphaPngEmbedsWhiteUnderItsTransparentBorder()
    {
        var png = RasterPngFixture.MakeRgbaPngBytes(Size, Size, (x, y) => { var (g, a) = Frame(x, y); return (g, g, g, a); });

        var data = Passthrough(png);

        Assert.Equal(PngPassthroughColorSpace.Rgb, data.ColorSpace);
        AssertAllWhite(data, 3);
        AssertFrameAlpha(data);
    }

    [Fact]
    public void AGrayAlphaPngStaysGray()
    {
        var png = RawPng(colorType: 4, (x, y) => { var (g, a) = Frame(x, y); return [g, a]; });

        var data = Passthrough(png);

        Assert.Equal(PngPassthroughColorSpace.Gray, data.ColorSpace);
        AssertAllWhite(data, 1);
        AssertFrameAlpha(data);
    }

    [Fact]
    public void APaletteWithPartialAlphaAndATransparentEntryBecomesRgb()
    {
        var png = RasterPngFixture.MakeIndexedPngBytesWithTrns(Size, Size, [(0, 0, 0), (255, 255, 255), (255, 255, 255)], [0, 128, 255],
            (x, y) => Frame(x, y).Alpha switch { 0 => 0, 128 => 1, _ => 2 });

        var data = Passthrough(png);

        Assert.Equal(PngPassthroughColorSpace.Rgb, data.ColorSpace);
        Assert.Null(data.PaletteRgb);
        Assert.Equal((byte)8, data.BitDepth);
        AssertAllWhite(data, 3);
        AssertFrameAlpha(data);
    }

    [Fact]
    public void ASourceWhoseTransparentPixelsAlreadyMatchKeepsTheSplitBytes()
    {
        var png = RasterPngFixture.MakeRgbaPngBytes(Size, Size, (x, y) => (255, 255, 255, Frame(x, y).Alpha));

        var data = Passthrough(png);

        Assert.True(PngPassthrough.TryRead(new MemoryStream(png), out var info));
        Assert.True(PngAlphaSplit.TrySplit(in info, out var split));
        Assert.Equal(split.ColorData ?? info.IdatData, data.IdatData);
    }

    [Fact]
    public void ADecodedInterlacedPngEmbedsWhiteUnderItsTransparentBorder()
    {
        using var image = PeachImage.Image.Create(Size, Size, PixelFormat.Rgba32);
        var pixels = image.GetPixelSpan();
        for (var i = 0; i < Size * Size; i++)
        {
            var (g, a) = Frame(i % Size, i / Size);
            pixels[i * 4] = pixels[i * 4 + 1] = pixels[i * 4 + 2] = g;
            pixels[i * 4 + 3] = a;
        }

        using var png = new MemoryStream();
        image.Save(png, "png", new PngEncoderOptions { ColorMode = PngColorMode.Truecolor, Interlace = true });

        var color = EmbeddedColor(png.ToArray());

        Assert.Equal(Size * Size * 3, color.Length);
        Assert.All(color, sample => Assert.Equal(255, sample));
    }

    [Fact]
    public void ARasterSurfaceEmbedsItsGlowColorUnderTransparentPixels()
    {
        var premultiplied = new byte[4 * 3];
        // clear, half-transparent red, opaque red
        new byte[] { 0, 0, 0, 0, 128, 0, 0, 128, 255, 0, 0, 255 }.CopyTo(premultiplied, 0);

        var data = RasterPlaneCodec.Encode(premultiplied, 3, 1, opaque: false);

        var rgba = RasterPlaneCodec.ToRgba(data, 3, 1);
        Assert.Equal([255, 0, 0, 0, 255, 0, 0, 128, 255, 0, 0, 255], rgba);
    }

    private static PngPassthroughData Passthrough(byte[] png)
    {
        ImageSource.ImageSourceImpl = new PeachImageSource();
        return ImageSource.FromBinary("test.png", () => png).PngPassthrough!.Value;
    }

    private static void AssertAllWhite(PngPassthroughData data, int channels)
    {
        var rows = Inflate(data.IdatData);
        Assert.Equal(Size * (1 + Size * channels), rows.Length);
        for (var i = 0; i < rows.Length; i++)
            Assert.Equal(i % (1 + Size * channels) == 0 ? 0 : 255, rows[i]);
    }

    private static void AssertFrameAlpha(PngPassthroughData data)
    {
        var rows = Inflate(data.AlphaIdatData!);
        for (var y = 0; y < Size; y++)
        {
            for (var x = 0; x < Size; x++)
                Assert.Equal(Frame(x, y).Alpha, rows[y * (1 + Size) + 1 + x]);
        }
    }

    /// <summary>The inflated color stream of the one image a saved document draws.</summary>
    private static byte[] EmbeddedColor(byte[] png)
    {
        var context = new PdfRenderContext();
        using var composer = new PdfComposer(context);
        using var image = context.ImageFromStream(new MemoryStream(png));
        composer.AddPage(100, 100).Canvas.DrawImage(image, new Rect(0, 0, 50, 50));

        using var stream = new MemoryStream();
        composer.Save(stream);
        var bytes = stream.ToArray();
        var text = Encoding.Latin1.GetString(bytes);

        // The color image is the one that points at a soft mask.
        var dictionary = text.IndexOf("/SMask", StringComparison.Ordinal);
        var start = text.IndexOf("stream", dictionary, StringComparison.Ordinal) + "stream".Length;
        while (bytes[start] is (byte)'\r' or (byte)'\n')
            start++;
        return Inflate(bytes[start..]);
    }

    private static byte[] Inflate(byte[] zlib)
    {
        using var input = new ZLibStream(new MemoryStream(zlib), CompressionMode.Decompress);
        using var output = new MemoryStream();
        input.CopyTo(output);
        return output.ToArray();
    }

    /// <summary>An 8-bit, non-interlaced PNG of a color type PeachImage's encoder is not asked for here.</summary>
    private static byte[] RawPng(byte colorType, Func<int, int, byte[]> samples)
    {
        using var rows = new MemoryStream();
        using (var zlib = new ZLibStream(rows, CompressionLevel.Optimal, leaveOpen: true))
        {
            for (var y = 0; y < Size; y++)
            {
                zlib.WriteByte(0);
                for (var x = 0; x < Size; x++)
                    zlib.Write(samples(x, y));
            }
        }

        using var png = new MemoryStream();
        png.Write([137, 80, 78, 71, 13, 10, 26, 10]);
        WriteChunk(png, "IHDR", [0, 0, 0, Size, 0, 0, 0, Size, 8, colorType, 0, 0, 0]);
        WriteChunk(png, "IDAT", rows.ToArray());
        WriteChunk(png, "IEND", []);
        return png.ToArray();
    }

    [Theory]
    [InlineData(1, 1, 3)]
    [InlineData(5, 1, 3)]
    [InlineData(1, 5, 1)]
    [InlineData(7, 6, 3)]
    [InlineData(16, 9, 1)]
    public void ApplyRowOverARowWindowMatchesApplyOverTheWholePlane(int width, int height, int channels)
    {
        var random = new Random(width * 31 + height);
        var alpha = new byte[width * height];
        var color = new byte[width * height * channels];
        random.NextBytes(color);
        for (var i = 0; i < alpha.Length; i++)
            alpha[i] = random.Next(3) == 0 ? (byte)random.Next(1, 256) : (byte)0;

        var expected = (byte[])color.Clone();
        AlphaBleed.Apply(expected, alpha, width, height, channels);

        var actual = (byte[])color.Clone();
        var rowBytes = width * channels;
        for (var y = 0; y < height; y++)
        {
            ReadOnlySpan<byte> Alpha(int r) => alpha.AsSpan(r * width, width);
            ReadOnlySpan<byte> Color(int r) => color.AsSpan(r * rowBytes, rowBytes);
            AlphaBleed.ApplyRow(
                y > 0 ? Alpha(y - 1) : default, Alpha(y), y + 1 < height ? Alpha(y + 1) : default,
                y > 0 ? Color(y - 1) : default, Color(y), y + 1 < height ? Color(y + 1) : default,
                actual.AsSpan(y * rowBytes, rowBytes), width, channels);
        }

        Assert.Equal(expected, actual);
    }

    private static void WriteChunk(Stream stream, string type, byte[] data)
    {
        byte[] body = [.. Encoding.ASCII.GetBytes(type), .. data];
        var crc = 0xFFFFFFFFu;
        foreach (var b in body)
        {
            crc ^= b;
            for (var k = 0; k < 8; k++)
                crc = (crc & 1) != 0 ? 0xEDB88320 ^ (crc >> 1) : crc >> 1;
        }

        var word = new byte[4];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(word, data.Length);
        stream.Write(word);
        stream.Write(body);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(word, ~crc);
        stream.Write(word);
    }
}
