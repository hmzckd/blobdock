using BlobDock.Core.Data;

namespace BlobDock.Api.Contracts;

public sealed record FileResponse(
    Guid FileId,
    string FileName,
    string ContentType,
    long Size,
    string Sha256,
    DateTimeOffset CreatedAt,
    ThumbnailStatus ThumbnailStatus);

public sealed record CreateLinkRequest(int? ExpiresInSeconds, string? Variant);

public sealed record LinkResponse(string Url, DateTimeOffset ExpiresAt);
