namespace BlobDock.Core.Data;

public sealed class Upload
{
    public Guid Id { get; set; }
    public Guid FileId { get; set; }
    public required string FileName { get; set; }
    public required string ContentType { get; set; }
    public long TotalSize { get; set; }
    public int PartSize { get; set; }
    public int PartCount { get; set; }
    public UploadStatus Status { get; set; }
    public required string S3UploadId { get; set; }
    public required string ObjectKey { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public List<UploadPart> Parts { get; set; } = [];
}

public enum UploadStatus
{
    InProgress,
    Completing,
    Completed,
    Aborted,
    Expired
}
