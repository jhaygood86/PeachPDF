using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using PeachDrawing.Core;
using PeachDrawing.PDF;
using PeachPDF.Tests.TestSupport;
using Xunit;

namespace PeachPDF.Tests.PdfBackendTests
{
    /// <summary>How <see cref="PdfRenderContext"/> takes in a font: from a stream it may have to wait for, and from a font it can already find by name.</summary>
    public class PdfRenderContextAddFontTests
    {
        [Fact]
        public async Task AddFont_AwaitsAStreamThatIsNotInMemoryOrAFile()
        {
            var context = new PdfRenderContext { PixelsPerPoint = 1.0 };
            string family = "Awaited " + Guid.NewGuid().ToString("N");
            using var stream = new AsyncOnlyStream(await File.ReadAllBytesAsync(BundledFonts.Ttf, TestContext.Current.CancellationToken));

            await context.AddFont(stream, family);

            Assert.True(context.IsFontExists(family));
        }

        [Fact]
        public async Task AddLocalFontFamily_RegistersAFontFoundByName_UnderTheGivenFamily()
        {
            var context = new PdfRenderContext { PixelsPerPoint = 1.0 };
            string family = "Local " + Guid.NewGuid().ToString("N");
            await using (var stream = File.OpenRead(BundledFonts.Ttf))
                await context.AddFont(stream, "Source " + Guid.NewGuid().ToString("N"));

            Assert.True(await context.AddLocalFontFamily(family, "Source Sans 3"));
            Assert.True(context.IsFontExists(family));
        }

        // A network stream in an app that forbids blocking reads: reading it any way but by awaiting throws.
        private sealed class AsyncOnlyStream(byte[] data) : Stream
        {
            private readonly MemoryStream _inner = new(data, writable: false);

            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                await Task.Yield();
                return await _inner.ReadAsync(buffer, cancellationToken);
            }

            public override int Read(byte[] buffer, int offset, int count) => throw new InvalidOperationException("A blocking read.");
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }
    }
}
