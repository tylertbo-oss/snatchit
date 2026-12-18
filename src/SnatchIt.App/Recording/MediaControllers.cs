using SnatchIt.App.Video;
using SnatchIt.Core.Library;
using SnatchIt.Core.Media;

namespace SnatchIt.App.Recording;

/// <summary>Entry points for the video editor (trim and export).</summary>
public static class VideoController
{
    public static void OpenEditor(string path, CaptureItem? item) => SnatchIt.App.Editor.EditorWindow.OpenVideo(path, item);
}

/// <summary>Entry points for the GIF creator.</summary>
public static class GifController
{
    public static void ShowCreator(string? videoPath, TrimRange? trim = null) => GifCreatorWindow.Show(videoPath, trim);
}
