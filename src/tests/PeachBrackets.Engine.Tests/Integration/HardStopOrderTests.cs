using PeachBrackets.Html.Handlers;
using PeachBrackets.Svg;
using PeachDrawing.Core;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace PeachBrackets.Engine.Tests.Integration
{
    /// <summary>
    /// Two stops at one position are a hard stop, drawn from the one specified first to the one
    /// specified last (CSS Images 3 §3.4.2). Expanding a repeating gradient sorted its stops with an
    /// unstable sort, which swapped such a pair in some tiles once there were more than 16 stops, and
    /// drew those tiles as ramps (issue #2568). SVG's <c>spreadMethod</c> expansion had the same sort.
    /// </summary>
    public class HardStopOrderTests
    {
        private static readonly PaintColor Black = PaintColor.Black;
        private static readonly PaintColor White = PaintColor.White;

        /// <summary>
        /// At every position two differently colored stops share, other than a seam where one tile or
        /// cycle ends and the next begins (white, then the next tile's black), the pair is black then
        /// white. Returns how many such hard stops there were.
        /// </summary>
        private static int AssertEveryHardStopIsBlackThenWhite(
            (PaintColor PaintColor, double Position)[] stops, double period)
        {
            var hardStops = 0;
            for (var i = 0; i + 1 < stops.Length; i++)
            {
                if (stops[i].Position != stops[i + 1].Position || stops[i].PaintColor == stops[i + 1].PaintColor) continue;

                var cycles = stops[i].Position / period;
                if (System.Math.Abs(cycles - System.Math.Round(cycles)) < 1e-3) continue;

                Assert.Equal(Black, stops[i].PaintColor);
                Assert.Equal(White, stops[i + 1].PaintColor);
                hardStops++;
            }

            return hardStops;
        }

        [Theory]
        [InlineData(0.1)]
        [InlineData(0.05)]
        [InlineData(1.0 / 15)]
        [InlineData(0.02)]
        public void ARepeatingGradientsHardStops_KeepTheirAuthoredOrderInEveryTile(double tile)
        {
            // A bar one tenth of the tile wide, then white: black, black | white, white.
            var bar = tile / 10;
            (PaintColor, double)[] stops = [(Black, 0), (Black, bar), (White, bar), (White, tile)];

            var expanded = CssImagePainter.ExpandRepeatingStops(stops);

            Assert.True(expanded.Length > 16, "fixture: the list must be long enough for List.Sort to be unstable");
            var hardStops = AssertEveryHardStopIsBlackThenWhite(expanded, tile);
            Assert.True(hardStops >= (int)(1 / tile) - 1, $"expected a hard stop in every tile, found {hardStops}");
        }

        [Fact]
        public void ASpreadMethodRepeat_KeepsEachCyclesHardStopInOrder()
        {
            (PaintColor, double)[] stops = [(Black, 0), (Black, 0.5), (White, 0.5), (White, 1)];
            var expanded = new List<(PaintColor PaintColor, double Position)>();
            const int cycles = 12;

            for (var k = 0; k < cycles; k++)
                SvgRenderer.AddSpreadCycle(expanded, stops, k, cycles, reflected: false);

            Assert.Equal(cycles, AssertEveryHardStopIsBlackThenWhite(SvgRenderer.SortStopsStably(expanded), 1.0 / cycles));
        }

        [Fact]
        public void ASpreadMethodReflect_MirrorsTheHardStop()
        {
            // Forwards the cycle is black then white; its mirror image is white then black. Walking the
            // stops forwards in a reflected cycle put black first at the mirrored offset as well, so the
            // reflected half was a white-to-black ramp followed by a black-to-white one.
            (PaintColor, double)[] stops = [(Black, 0), (Black, 0.5), (White, 0.5), (White, 1)];
            var expanded = new List<(PaintColor PaintColor, double Position)>();

            SvgRenderer.AddSpreadCycle(expanded, stops, 0, 2, reflected: false);
            SvgRenderer.AddSpreadCycle(expanded, stops, 1, 2, reflected: true);
            var sorted = SvgRenderer.SortStopsStably(expanded);

            Assert.Equal(
                [Black, Black, White, White, White, White, Black, Black],
                sorted.Select(s => s.PaintColor).ToArray());
            Assert.Equal([0, 0.25, 0.25, 0.5, 0.5, 0.75, 0.75, 1], sorted.Select(s => s.Position).ToArray());
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void EachSpreadCycle_IsPaddedToItsEdges_WhenItsStopsDoNotReachThem(bool reflect)
        {
            // Stops only at 0.5: each cycle is solid black before them and solid white after (mirrored when
            // reflected), never a ramp from one cycle's last color into the next cycle's first.
            (PaintColor, double)[] stops = [(Black, 0.5), (White, 0.5)];
            var expanded = new List<(PaintColor PaintColor, double Position)>();

            SvgRenderer.AddSpreadCycle(expanded, stops, 0, 2, reflected: false);
            SvgRenderer.AddSpreadCycle(expanded, stops, 1, 2, reflected: reflect);
            var sorted = SvgRenderer.SortStopsStably(expanded);

            PaintColor[] secondCycle = reflect ? [White, White, Black, Black] : [Black, Black, White, White];
            Assert.Equal([Black, Black, White, White, .. secondCycle], sorted.Select(s => s.PaintColor).ToArray());
            Assert.Equal([0, 0.25, 0.25, 0.5, 0.5, 0.75, 0.75, 1], sorted.Select(s => s.Position).ToArray());
        }
    }
}
