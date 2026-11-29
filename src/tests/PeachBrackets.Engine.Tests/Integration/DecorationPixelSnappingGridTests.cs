using PeachBrackets.Html.Paint;
using PeachDrawing.Core;
using PeachPDF.Tests.TestSupport;
using System.Numerics;
using Xunit;

namespace PeachBrackets.Engine.Tests.Integration
{
    /// <summary>Snapping on the device's pixel grid under a translation, and a sliced box's two rectangles.</summary>
    public class DecorationPixelSnappingGridTests
    {
        private const double Px = 0.75;

        private sealed class Surface : TestRecordingGraphics
        {
            public Matrix3x2 Transform { get; set; } = Matrix3x2.Identity;
            public override Matrix3x2 CurrentTransform => Transform;
        }

        [Fact]
        public void OnThePixelGrid_IsTrueForAnIdentityOrAWholePixelTranslation_AndFalseOtherwise()
        {
            Assert.True(DecorationPixelSnapping.OnThePixelGrid(new Surface()));
            Assert.True(DecorationPixelSnapping.OnThePixelGrid(new Surface { Transform = Matrix3x2.CreateTranslation((float)(10 * Px), (float)(-4 * Px)) }));
            Assert.False(DecorationPixelSnapping.OnThePixelGrid(new Surface { Transform = Matrix3x2.CreateTranslation((float)(10.5 * Px), 0) }));
            Assert.False(DecorationPixelSnapping.OnThePixelGrid(new Surface { Transform = Matrix3x2.CreateTranslation(0, (float)(3.25 * Px)) }));
            Assert.False(DecorationPixelSnapping.OnThePixelGrid(new Surface { Transform = Matrix3x2.CreateScale(2) }));
            Assert.False(DecorationPixelSnapping.OnThePixelGrid(new Surface { Transform = Matrix3x2.CreateRotation(0.2f) }));
            Assert.False(DecorationPixelSnapping.OnThePixelGrid(new Surface { PixelsPerPointOverride = 0, Transform = Matrix3x2.CreateTranslation(3, 3) }));
        }

        [Fact]
        public void SnapCoordinate_RoundsToACssPixel_OnTheGrid_AndLeavesTheValueOffIt()
        {
            Assert.Equal(94 * Px, DecorationPixelSnapping.SnapCoordinate(new Surface(), 70.87), 6);
            Assert.Equal(94 * Px, DecorationPixelSnapping.SnapCoordinate(new Surface { Transform = Matrix3x2.CreateTranslation((float)(5 * Px), 0) }, 70.87), 6);
            Assert.Equal(70.87, DecorationPixelSnapping.SnapCoordinate(new Surface { Transform = Matrix3x2.CreateRotation(0.2f) }, 70.87));
            Assert.Equal(70.87, DecorationPixelSnapping.SnapCoordinate(new Surface { PixelsPerPointOverride = 0 }, 70.87));
        }

        [Fact]
        public void SnapBaselineUnderTranslation_PutsTheBaselineOnAWholeDevicePixel_CountingTheTranslation()
        {
            // Without a transform it is the plain baseline snap.
            var plain = DecorationPixelSnapping.SnapBaselineUnderTranslation(new Surface(), 10.2, 7.3);
            Assert.Equal(DecorationPixelSnapping.SnapBaseline(new Surface(), 10.2, 7.3), plain, 9);

            // Moved by a fractional amount, the baseline as drawn (top + ascent + the translation) is a whole pixel.
            const double Move = 3.3;
            var g = new Surface { Transform = Matrix3x2.CreateTranslation(0, (float)Move) };
            var top = DecorationPixelSnapping.SnapBaselineUnderTranslation(g, 10.2, 7.3);
            var drawnBaseline = (top + 7.3 + Move) / Px;
            Assert.Equal(Math.Round(drawnBaseline), drawnBaseline, 3);

            // Any transform that is not a translation leaves the top alone, as does a degenerate grid.
            Assert.Equal(10.2, DecorationPixelSnapping.SnapBaselineUnderTranslation(new Surface { Transform = Matrix3x2.CreateScale(2) }, 10.2, 7.3));
            Assert.Equal(10.2, DecorationPixelSnapping.SnapBaselineUnderTranslation(new Surface { PixelsPerPointOverride = 0, Transform = Matrix3x2.CreateTranslation(0, 3) }, 10.2, 7.3));
        }

        [Fact]
        public void ASlicedBox_SnapsItsUnbrokenStripEverywhere_AndItsSliceOnlyOnTheEdgesItOwns()
        {
            var strip = Rect.FromLTRB(70.87, 10.2, 193.9, 40.5);
            var slice = Rect.FromLTRB(70.87, 10.2, 120.4, 40.5);

            var owning = DecorationPixelSnapping.Snap(new Surface(),
                new BoxDecorationGeometry(strip, slice, HasLeftEdge: true, HasRightEdge: false, HasTopEdge: true, HasBottomEdge: true, NeedsClip: true));
            Assert.Equal(94 * Px, owning.DecorationRect.Left, 6);
            Assert.Equal(259 * Px, owning.DecorationRect.Right, 6);
            Assert.Equal(94 * Px, owning.ClipRect.Left, 6);
            Assert.Equal(120.4, owning.ClipRect.Right, 6);

            var everyEdge = DecorationPixelSnapping.Snap(new Surface(),
                new BoxDecorationGeometry(strip, slice, HasLeftEdge: true, HasRightEdge: false, HasTopEdge: true, HasBottomEdge: true, NeedsClip: true, SnapsEveryEdge: true));
            Assert.NotEqual(120.4, everyEdge.ClipRect.Right, 6);
            Assert.Equal(everyEdge.ClipRect.Right / Px, Math.Round(everyEdge.ClipRect.Right / Px), 6);

            var unclipped = DecorationPixelSnapping.Snap(new Surface(), BoxDecorationGeometry.Unbroken(strip));
            Assert.Equal(unclipped.DecorationRect, unclipped.ClipRect);
        }
    }
}
