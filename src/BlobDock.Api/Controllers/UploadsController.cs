using System.Net;
using System.Text.RegularExpressions;
using Amazon.S3;
using Amazon.S3.Model;
using BlobDock.Api.Contracts;
using BlobDock.Api.Errors;
using BlobDock.Api.Security;
using BlobDock.Core.Data;
using BlobDock.Core.Storage;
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
    TimeProvider time) : ControllerBase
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
