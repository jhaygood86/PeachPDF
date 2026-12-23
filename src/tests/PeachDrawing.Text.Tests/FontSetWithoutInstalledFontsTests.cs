using System.Linq;
using PeachDrawing.Text;
using Xunit;

namespace PeachDrawing.Text.Tests;

/// <summary>A <see cref="FontSet"/> made with <c>includeInstalledFonts: false</c> sees only the fonts added to it, so it draws the same on every machine.</summary>
public class FontSetWithoutInstalledFontsTests
{
    [Fact]
    public void ADefaultSetSeesTheInstalledFonts_AndAnIsolatedOneDoesNot()
    {
        Assert.True(new FontSet().IncludesInstalledFonts);
        Assert.True(new FontSet(includeInstalledFonts: true).IncludesInstalledFonts);

        var isolated = new FontSet(includeInstalledFonts: false);
        Assert.False(isolated.IncludesInstalledFonts);

        foreach (var installed in FontSet.InstalledFamilyNames.Take(20))
            Assert.False(isolated.TryFindFamily(installed, out _), installed);
    }

    [Fact]
    public void AnIsolatedSetFindsTheFontsAddedToIt()
    {
        var isolated = new FontSet(includeInstalledFonts: false);
        var family = isolated.AddData(System.IO.File.ReadAllBytes(System.IO.Path.Combine(System.AppContext.BaseDirectory, "SourceSans3-Regular.ttf")),
            new AddOptions { FamilyName = "Isolated Test" });

        Assert.True(isolated.TryFindFamily("Isolated Test", out _));
        Assert.Equal(["Isolated Test"], isolated.AddedFamilyNames);
        Assert.NotNull(family);
    }
}
