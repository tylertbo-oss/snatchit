using SnatchIt.Core.Geometry;
using SnatchIt.Core.Util;
using Xunit;

namespace SnatchIt.Core.Tests;

public class ColorSampleTests
{
    [Fact]
    public void CopyUsesTheSameRgbChannelsInBothFormats()
    {
        var pixel = new ArgbColor(32, 1, 170, 255);
        Assert.Equal("#01AAFF", ColorSamples.ClipboardText(pixel, rgb: false));
        Assert.Equal("rgb(1, 170, 255)", ColorSamples.ClipboardText(pixel, rgb: true));
        Assert.Equal(new[] { "#01AAFF" }, ColorSamples.Recent(null, pixel));
    }

    [Fact]
    public void HistoryMovesARepeatedSampleToTheFrontAndDropsTheOldest()
    {
        var row = new[] { "#000001", "#000002", "#000003", "#000004", "#000005", "#000006" };
        var reordered = ColorSamples.Recent(row, ArgbColor.FromRgb(0, 0, 4));
        Assert.Equal(new[] { "#000004", "#000001", "#000002", "#000003", "#000005", "#000006" }, reordered);
        Assert.Equal(new[] { "#FFFFFF", "#000004", "#000001", "#000002", "#000003", "#000005" },
            ColorSamples.Recent(reordered, ArgbColor.White));
    }

    [Fact]
    public void OlderOrDamagedHistoryDoesNotCreateInvalidSwatches()
    {
        Assert.Empty(ColorSamples.Recent(null));
        var history = new string?[] { null, "", "#bad", "#FFFFFF00", "#xyz123", "#abcdef", "#ABCDEF", "#000000" };
        Assert.Equal(new[] { "#ABCDEF", "#000000" }, ColorSamples.Recent(history));
    }
}
