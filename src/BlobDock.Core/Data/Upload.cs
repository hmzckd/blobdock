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

    public static int CountParts(long totalSize, int partSize) => (int)((totalSize + partSize - 1) / partSize);

    public static string ObjectKeyFor(Guid fileId) => $"files/{fileId}";

    public long ExpectedSizeOf(int partNumber) =>
        partNumber < PartCount ? PartSize : TotalSize - (long)PartSize * (PartCount - 1);

    public bool HasPart(int partNumber) => partNumber >= 1 && partNumber <= PartCount;

    public bool IsExpired(DateTimeOffset now) => now >= ExpiresAt;

    public bool AcceptsChanges(DateTimeOffset now) => Status == UploadStatus.InProgress && !IsExpired(now);
}

public enum UploadStatus
{
    InProgress,
    Completing,
    Completed,
    Aborted,
    Expired
}
