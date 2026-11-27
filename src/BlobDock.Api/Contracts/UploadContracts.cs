using System.ComponentModel.DataAnnotations;
using BlobDock.Core.Data;

namespace BlobDock.Api.Contracts;

public sealed record CreateUploadRequest(
    [Required, StringLength(255, MinimumLength = 1)] string FileName,
    long Size,
    int PartSize,
    [StringLength(255)] string? ContentType);

public sealed record CreateUploadResponse(Guid UploadId, int PartSize, int PartCount, DateTimeOffset ExpiresAt);

public sealed record PartResponse(int PartNumber, long Size, string Sha256);

public sealed record PartUploadedResponse(int PartNumber, long Size, string Sha256, string ETag);

public sealed record UploadResponse(
    Guid UploadId,
    string FileName,
    string ContentType,
    long Size,
    int PartSize,
    int PartCount,
    UploadStatus Status,
    DateTimeOffset ExpiresAt,
    Guid? FileId,
    IReadOnlyList<PartResponse> ReceivedParts,
    IReadOnlyList<int> MissingParts);

public sealed record CompleteUploadRequest([Required] string Sha256);

public sealed record CompleteUploadResponse(Guid FileId, long Size, string Sha256);
