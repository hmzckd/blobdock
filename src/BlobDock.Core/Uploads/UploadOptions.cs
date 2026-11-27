namespace BlobDock.Core.Uploads;

public sealed class UploadOptions
{
    public const string Section = "Uploads";
    public const int MiB = 1024 * 1024;

    public int MinPartSize { get; set; } = 5 * MiB;
    public int MaxPartSize { get; set; } = 64 * MiB;
    public long MaxFileSize { get; set; } = 5L * 1024 * MiB;
    public int MaxParts { get; set; } = 1000;
    public TimeSpan SessionLifetime { get; set; } = TimeSpan.FromHours(24);
}
