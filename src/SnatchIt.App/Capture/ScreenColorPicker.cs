using SnatchIt.App.Shell;

namespace SnatchIt.App.Capture;

/// <summary>Read the same physical pixel shown by the loupe, without creating a library entry.</summary>
internal static class ScreenColorPicker
{
    public static async Task PickAsync()
    {
        var result = await RegionSelector.SelectAsync(SelectionPurpose.PickColor);
        if (result == null) return;

        int x = result.Bounds.X - result.FrozenBounds.X;
        int y = result.Bounds.Y - result.FrozenBounds.Y;
        SampledColors.Copy(result.Frozen.GetColor(x, y), result.Action == SelectionAction.CopyRgb);
    }
}
