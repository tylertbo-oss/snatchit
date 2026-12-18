namespace SnatchIt.Core.Library;

public enum CaptureKind { Image, Video, Gif, Instruction }

public sealed class CaptureItem
{
    public long Id { get; set; }
    public CaptureKind Kind { get; set; }
    /// <summary>Main file (image/video/gif/instruction json). Absolute path.</summary>
    public string FilePath { get; set; } = "";
    /// <summary>Editable project (.snatchit) for annotated images, if any.</summary>
    public string? ProjectPath { get; set; }
    public string? ThumbnailPath { get; set; }
    public string Title { get; set; } = "";
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime ModifiedUtc { get; set; } = DateTime.UtcNow;
    public int Width { get; set; }
    public int Height { get; set; }
    public long DurationMs { get; set; }
    public long FileSize { get; set; }
    public string? SourceApp { get; set; }
    public string? SourceTitle { get; set; }
    public bool Favorite { get; set; }
    public string? OcrText { get; set; }
    public string? Notes { get; set; }
    public List<string> Tags { get; set; } = new();

    public string FileName => Path.GetFileName(FilePath);
}

public sealed record Collection(long Id, string Name, DateTime CreatedUtc, int ItemCount);

public enum LibrarySort { Relevance, Newest, Oldest, Largest, Name }

public sealed record LibraryStats(int Count, long TotalBytes, int Images, int Videos, int Gifs, int Instructions);
