using Amazon.S3;
using Amazon.S3.Model;
using BlobDock.Api.Contracts;
using BlobDock.Api.Errors;
using BlobDock.Api.Security;
using BlobDock.Core.Data;
using BlobDock.Core.Storage;
using BlobDock.Core.Uploads;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;

namespace BlobDock.Api.Controllers;

[ApiController]
[RequireApiKey]
[Route("api/uploads")]
public sealed class UploadsController(
    BlobDockDbContext db,
    IAmazonS3 s3,
    IOptions<StorageOptions> storage,
    IOptions<UploadOptions> limits,
    TimeProvider time) : ControllerBase
{
    private const string DefaultContentType = "application/octet-stream";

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

    private ObjectResult UploadNotFound() =>
        Problems.Result(HttpContext, StatusCodes.Status404NotFound, "Upload not found.");
}
