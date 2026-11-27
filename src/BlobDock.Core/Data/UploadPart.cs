namespace BlobDock.Core.Data;

public sealed class UploadPart
{
    public Guid UploadId { get; set; }
    public int PartNumber { get; set; }
    public long Size { get; set; }
    public required string Sha256 { get; set; }
    public required string ETag { get; set; }
    public DateTimeOffset UploadedAt { get; set; }
}
