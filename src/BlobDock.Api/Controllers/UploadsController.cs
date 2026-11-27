using System.Net;
using System.Text.RegularExpressions;
using Amazon.S3;
using Amazon.S3.Model;
using BlobDock.Api.Contracts;
using BlobDock.Api.Errors;
using BlobDock.Api.Security;
using BlobDock.Core.Data;
using BlobDock.Core.Storage;
using BlobDock.Core.Thumbnails;
using BlobDock.Core.Uploads;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;

namespace BlobDock.Api.Controllers;

[ApiController]
[RequireApiKey]
[Route("api/uploads")]
public sealed partial class UploadsController(
    BlobDockDbContext db,
    IAmazonS3 s3,
    IOptions<StorageOptions> storage,
    IOptions<UploadOptions> limits,
    IThumbnailScheduler thumbnails,
    TimeProvider time,
    IHostApplicationLifetime lifetime,
    ILogger<UploadsController> logger) : ControllerBase
{
    private const string DefaultContentType = "application/octet-stream";
    public const string Sha256Header = "X-Content-SHA256";

    [HttpPost]
    public async Task<ActionResult<CreateUploadResponse>> Create(CreateUploadRequest request, CancellationToken ct)
    {
        ValidateCreate(request);
        if (!ModelState.IsValid)
        {
            return ValidationProblem(ModelState);
        }

        var now = time.GetUtcNow();
        var fileId = Guid.CreateVersion7(now);
        var objectKey = Upload.ObjectKeyFor(fileId);
        var contentType = string.IsNullOrWhiteSpace(request.ContentType) ? DefaultContentType : request.ContentType;

        var multipart = await s3.InitiateMultipartUploadAsync(new InitiateMultipartUploadRequest
        {
            BucketName = storage.Value.Bucket,
            Key = objectKey,
            ContentType = contentType
        }, ct);

        var upload = new Upload
        {
            Id = Guid.CreateVersion7(now),
            FileId = fileId,
            FileName = request.FileName,
            ContentType = contentType,
            TotalSize = request.Size,
            PartSize = request.PartSize,
            PartCount = Upload.CountParts(request.Size, request.PartSize),
            Status = UploadStatus.InProgress,
            S3UploadId = multipart.UploadId,
            ObjectKey = objectKey,
            CreatedAt = now,
            ExpiresAt = now + limits.Value.SessionLifetime
        };
        db.Uploads.Add(upload);
        await db.SaveChangesAsync(ct);

        return CreatedAtAction(
            nameof(Get),
            new { id = upload.Id },
            new CreateUploadResponse(upload.Id, upload.PartSize, upload.PartCount, upload.ExpiresAt));
    }

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<UploadResponse>> Get(Guid id, CancellationToken ct)
    {
        var upload = await db.Uploads
            .AsNoTracking()
            .Include(u => u.Parts.OrderBy(p => p.PartNumber))
            .SingleOrDefaultAsync(u => u.Id == id, ct);

        if (upload is null)
        {
            return UploadNotFound();
        }

        var received = upload.Parts.Select(p => new PartResponse(p.PartNumber, p.Size, p.Sha256)).ToList();
        var receivedNumbers = upload.Parts.Select(p => p.PartNumber).ToHashSet();
        var missing = Enumerable.Range(1, upload.PartCount).Where(n => !receivedNumbers.Contains(n)).ToList();

        return new UploadResponse(
            upload.Id,
            upload.FileName,
            upload.ContentType,
            upload.TotalSize,
            upload.PartSize,
            upload.PartCount,
            upload.Status,
            upload.ExpiresAt,
            upload.Status == UploadStatus.Completed ? upload.FileId : null,
            received,
            missing);
    }

    [HttpPut("{id:guid}/parts/{partNumber:int}")]
    [Consumes("application/octet-stream")]
    public async Task<ActionResult<PartUploadedResponse>> UploadPart(
        Guid id,
        int partNumber,
        [FromHeader(Name = Sha256Header)] string? sha256,
        CancellationToken ct)
    {
        var upload = await db.Uploads.AsNoTracking().SingleOrDefaultAsync(u => u.Id == id, ct);
        if (upload is null)
        {
            return UploadNotFound();
        }

        if (!upload.HasPart(partNumber))
        {
            ModelState.AddModelError(nameof(partNumber), $"The part number must be between 1 and {upload.PartCount}.");
        }

        if (sha256 is null || !Sha256Hex().IsMatch(sha256))
        {
            ModelState.AddModelError(Sha256Header, "Send the SHA-256 of the part as 64 hex characters.");
        }

        if (Request.ContentLength is null)
        {
            ModelState.AddModelError("Content-Length", "The Content-Length header is required.");
        }

        if (!ModelState.IsValid)
        {
            return ValidationProblem(ModelState);
        }

        var now = time.GetUtcNow();
        if (!upload.AcceptsChanges(now))
        {
            return UploadNotInProgress(upload, now);
        }

        var expectedSize = upload.ExpectedSizeOf(partNumber);
        if (Request.ContentLength > expectedSize)
        {
            return Problems.Result(HttpContext, StatusCodes.Status413PayloadTooLarge, "The part is too large.",
                $"Part {partNumber} must be exactly {expectedSize} bytes.");
        }

        if (Request.ContentLength < expectedSize)
        {
            ModelState.AddModelError("Content-Length", $"Part {partNumber} must be exactly {expectedSize} bytes.");
            return ValidationProblem(ModelState);
        }

        var bodySize = HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (bodySize is { IsReadOnly: false })
        {
            bodySize.MaxRequestBodySize = expectedSize;
        }

        await using var spool = new FileStream(
            Path.Combine(Path.GetTempPath(), $"blobdock-{Guid.NewGuid()}.part"),
            FileMode.CreateNew,
            FileAccess.ReadWrite,
            FileShare.None,
            bufferSize: 81920,
            FileOptions.Asynchronous | FileOptions.DeleteOnClose);

        string computed;
        await using (var body = new HashingReadStream(Request.Body))
        {
            await body.CopyToAsync(spool, ct);
            computed = body.HashHex();
        }

        if (!string.Equals(computed, sha256, StringComparison.OrdinalIgnoreCase))
        {
            return Problems.Result(HttpContext, StatusCodes.Status422UnprocessableEntity, "The part checksum does not match.",
                $"The server computed {computed} for part {partNumber}. Send the part again.");
        }

        spool.Position = 0;
        PartUploadedResponse stored;
        try
        {
            var response = await s3.UploadPartAsync(new UploadPartRequest
            {
                BucketName = storage.Value.Bucket,
                Key = upload.ObjectKey,
                UploadId = upload.S3UploadId,
                PartNumber = partNumber,
                PartSize = expectedSize,
                InputStream = spool
            }, ct);
            stored = new PartUploadedResponse(partNumber, expectedSize, computed, response.ETag);
        }
        catch (AmazonS3Exception exception) when (exception.StatusCode == HttpStatusCode.NotFound)
        {
            return Problems.Result(HttpContext, StatusCodes.Status409Conflict, "The upload is no longer in progress.");
        }

        var saved = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO upload_parts (upload_id, part_number, size, sha256, etag, uploaded_at)
            SELECT {id}, {partNumber}, {stored.Size}, {stored.Sha256}, {stored.ETag}, {now}
            WHERE EXISTS (SELECT 1 FROM uploads WHERE id = {id} AND status = 'IN_PROGRESS')
            ON CONFLICT (upload_id, part_number) DO UPDATE
            SET size = EXCLUDED.size, sha256 = EXCLUDED.sha256, etag = EXCLUDED.etag, uploaded_at = EXCLUDED.uploaded_at
            """, ct);

        if (saved == 0)
        {
            return Problems.Result(HttpContext, StatusCodes.Status409Conflict, "The upload is no longer in progress.");
        }

        return stored;
    }

    [HttpPost("{id:guid}/complete")]
    public async Task<ActionResult<CompleteUploadResponse>> Complete(
        Guid id,
        CompleteUploadRequest request,
        CancellationToken ct)
    {
        if (!Sha256Hex().IsMatch(request.Sha256))
        {
            ModelState.AddModelError(nameof(request.Sha256), "Send the SHA-256 of the whole file as 64 hex characters.");
            return ValidationProblem(ModelState);
        }

        var now = time.GetUtcNow();
        var claimed = await db.Uploads
            .Where(u => u.Id == id && u.Status == UploadStatus.InProgress && u.ExpiresAt > now)
            .ExecuteUpdateAsync(set => set.SetProperty(u => u.Status, UploadStatus.Completing), ct);

        var upload = await db.Uploads.AsNoTracking().Include(u => u.Parts).SingleOrDefaultAsync(u => u.Id == id, ct);
        if (upload is null)
        {
            return UploadNotFound();
        }

        if (claimed == 0)
        {
            return UploadNotInProgress(upload, now);
        }

        ct = lifetime.ApplicationStopping;

        var received = upload.Parts.Select(p => p.PartNumber).ToHashSet();
        var missing = Enumerable.Range(1, upload.PartCount).Where(n => !received.Contains(n)).ToList();
        if (missing.Count > 0)
        {
            await MoveAsync(id, UploadStatus.Completing, UploadStatus.InProgress, ct);
            return Problems.Result(HttpContext, StatusCodes.Status409Conflict, "Some parts are missing.",
                $"{missing.Count} of {upload.PartCount} parts have not been uploaded yet.",
                new Dictionary<string, object?> { ["missingParts"] = missing });
        }

        try
        {
            await s3.CompleteMultipartUploadAsync(new CompleteMultipartUploadRequest
            {
                BucketName = storage.Value.Bucket,
                Key = upload.ObjectKey,
                UploadId = upload.S3UploadId,
                PartETags = upload.Parts
                    .OrderBy(p => p.PartNumber)
                    .Select(p => new PartETag(p.PartNumber, p.ETag))
                    .ToList()
            }, ct);
        }
        catch (AmazonS3Exception exception) when (exception.StatusCode == HttpStatusCode.BadRequest)
        {
            await MoveAsync(id, UploadStatus.Completing, UploadStatus.InProgress, ct);
            return Problems.Result(HttpContext, StatusCodes.Status409Conflict, "The parts changed while completing.",
                "A part was replaced during the request. Check the parts and complete again.");
        }

        var sha256 = await HashStoredObjectAsync(upload.ObjectKey, ct);
        if (!string.Equals(sha256, request.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            await s3.DeleteObjectAsync(storage.Value.Bucket, upload.ObjectKey, ct);
            await MoveAsync(id, UploadStatus.Completing, UploadStatus.Aborted, ct);
            return Problems.Result(HttpContext, StatusCodes.Status422UnprocessableEntity, "The file checksum does not match.",
                $"The joined file has SHA-256 {sha256}. The upload was aborted; start a new one.");
        }

        var file = new StoredFile
        {
            Id = upload.FileId,
            FileName = upload.FileName,
            ContentType = upload.ContentType,
            Size = upload.TotalSize,
            Sha256 = sha256,
            ObjectKey = upload.ObjectKey,
            ThumbnailStatus = ThumbnailStatus.Pending,
            CreatedAt = time.GetUtcNow()
        };

        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            db.Files.Add(file);
            await db.SaveChangesAsync(ct);
            await MoveAsync(id, UploadStatus.Completing, UploadStatus.Completed, ct);
            await transaction.CommitAsync(ct);
        }

        try
        {
            thumbnails.Schedule(file.Id);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Could not queue the thumbnail of {FileId}; the sweeper will queue it later", file.Id);
        }

        return Created($"/api/files/{file.Id}", new CompleteUploadResponse(file.Id, file.Size, file.Sha256));
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Abort(Guid id, CancellationToken ct)
    {
        var aborted = await MoveAsync(id, UploadStatus.InProgress, UploadStatus.Aborted, ct);
        var upload = await db.Uploads.AsNoTracking().SingleOrDefaultAsync(u => u.Id == id, ct);
        if (upload is null)
        {
            return UploadNotFound();
        }

        if (!aborted)
        {
            return UploadNotInProgress(upload, time.GetUtcNow());
        }

        try
        {
            await s3.AbortMultipartUploadAsync(storage.Value.Bucket, upload.ObjectKey, upload.S3UploadId, ct);
        }
        catch (AmazonS3Exception exception) when (exception.StatusCode == HttpStatusCode.NotFound)
        {
        }

        return NoContent();
    }

    private async Task<bool> MoveAsync(Guid id, UploadStatus from, UploadStatus to, CancellationToken ct) =>
        await db.Uploads
            .Where(u => u.Id == id && u.Status == from)
            .ExecuteUpdateAsync(set => set.SetProperty(u => u.Status, to), ct) == 1;

    private async Task<string> HashStoredObjectAsync(string key, CancellationToken ct)
    {
        using var stored = await s3.GetObjectAsync(storage.Value.Bucket, key, ct);
        await using var hashing = new HashingReadStream(stored.ResponseStream);
        await hashing.CopyToAsync(Stream.Null, ct);
        return hashing.HashHex();
    }

    private void ValidateCreate(CreateUploadRequest request)
    {
        var options = limits.Value;

        if (request.FileName.Any(c => char.IsControl(c) || c is '/' or '\\'))
        {
            ModelState.AddModelError(nameof(request.FileName), "The file name must not contain control characters or slashes.");
        }

        if (request.Size < 1 || request.Size > options.MaxFileSize)
        {
            ModelState.AddModelError(nameof(request.Size), $"The size must be between 1 and {options.MaxFileSize} bytes.");
        }

        if (request.PartSize < options.MinPartSize || request.PartSize > options.MaxPartSize)
        {
            ModelState.AddModelError(nameof(request.PartSize), $"The part size must be between {options.MinPartSize} and {options.MaxPartSize} bytes.");
        }
        else if (request.Size >= 1 && Upload.CountParts(request.Size, request.PartSize) > options.MaxParts)
        {
            ModelState.AddModelError(nameof(request.PartSize), $"The file would have more than {options.MaxParts} parts. Use a bigger part size.");
        }

        if (!string.IsNullOrWhiteSpace(request.ContentType) && !MediaTypeHeaderValue.TryParse(request.ContentType, out _))
        {
            ModelState.AddModelError(nameof(request.ContentType), "The content type is not a valid media type.");
        }
    }

    private ObjectResult UploadNotInProgress(Upload upload, DateTimeOffset now) =>
        Problems.Result(HttpContext, StatusCodes.Status409Conflict, "The upload is no longer in progress.",
            upload.Status == UploadStatus.InProgress && upload.IsExpired(now)
                ? $"The upload expired at {upload.ExpiresAt:O}."
                : $"The upload is {upload.Status}.");

    [GeneratedRegex("^[0-9a-fA-F]{64}$")]
    private static partial Regex Sha256Hex();

    private ObjectResult UploadNotFound() =>
        Problems.Result(HttpContext, StatusCodes.Status404NotFound, "Upload not found.");
}
