namespace BlobDock.Core.Data;

public sealed class StoredFile
{
    public Guid Id { get; set; }
    public required string FileName { get; set; }
    public required string ContentType { get; set; }
    public long Size { get; set; }
    public required string Sha256 { get; set; }
    public required string ObjectKey { get; set; }
    public ThumbnailStatus ThumbnailStatus { get; set; }
    public string? ThumbnailKey { get; set; }
    public long? ThumbnailSize { get; set; }
    public string? ThumbnailSha256 { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? DeletedAt { get; set; }
    public DateTimeOffset? ObjectDeletedAt { get; set; }
}

public enum ThumbnailStatus
{
    None,
    Pending,
    Ready,
    Failed
}
