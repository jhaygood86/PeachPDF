using System;
using System.IO;
using System.Linq;
using System.Threading;
using PeachDrawing.Text;
using PeachDrawing.Text.Internal.Fonts;
using PeachPDF.Tests.TestSupport;
using Xunit;

namespace PeachDrawing.Text.Tests.Fonts
{
    public class FontFactoryConcurrencyTests
    {
        [Fact]
        public void ARegisteredFontSource_IsFoundWhileOtherThreadsRegisterFaces()
        {
            const int facesAdded = 5_000;
            var resolver = new OneFontResolver(File.ReadAllBytes(BundledFonts.Ttf));
            var prefix = "concurrent-face-" + Guid.NewGuid().ToString("N");
            var options = new FontResolvingOptions(FaceStyle.Regular);

            var known = FontFactory.ResolveTypeface(prefix, options, null!, resolver).FaceName;
            var expected = FontFactory.GetFontSourceByFontName(known);
            Assert.NotNull(expected);

            var adding = true;
            var lookups = 0L;
            var misses = 0L;

            var readers = Enumerable.Range(0, Math.Clamp(Environment.ProcessorCount - 1, 1, 4)).Select(_ => new Thread(() =>
            {
                while (Volatile.Read(ref adding))
                {
                    Interlocked.Increment(ref lookups);

                    if (!ReferenceEquals(FontFactory.GetFontSourceByFontName(known), expected))
                        Interlocked.Increment(ref misses);
                }
            }) { IsBackground = true }).ToList();

            readers.ForEach(r => r.Start());

            Assert.True(SpinWait.SpinUntil(() => Interlocked.Read(ref lookups) > 0, TimeSpan.FromSeconds(30)), "No reader started.");

            // Every face is new, so the cache grows, and is rebuilt, under the readers
            for (var i = 0; i < facesAdded; i++)
                FontFactory.ResolveTypeface($"{prefix}-{i}", options, null!, resolver);

            Volatile.Write(ref adding, false);
            readers.ForEach(r => r.Join());

            Assert.True(misses == 0, $"{misses} of {lookups} lookups did not find a registered font.");
        }

        private sealed class OneFontResolver(byte[] font) : IFontResolver
        {
            public FontResolverInfo ResolveTypeface(string familyName, bool isBold, bool isItalic) => new(familyName);

            public FontResolverInfo ResolveTypeface(string familyName, int weight, bool isItalic) => new(familyName);

            public FontResolverInfo ResolveTypeface(string familyName, int weight, bool isItalic, int stretch) => new(familyName);

            public FontResolverInfo ResolveFace(string familyName, FaceRequest request) => new(familyName);

            public byte[] GetFont(string fontFaceName) => font;
        }
    }
}
