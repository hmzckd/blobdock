namespace BlobDock.Worker.Thumbnails;

public sealed class ThumbnailOptions
{
    public const string Section = "Thumbnails";

    public int Width { get; set; } = 256;
    public int Quality { get; set; } = 80;
    public long MaxSourceBytes { get; set; } = 50L * 1024 * 1024;
    public long MaxPixels { get; set; } = 25_000_000;
}
