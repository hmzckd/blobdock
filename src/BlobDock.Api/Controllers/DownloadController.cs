using System.Net;
using Amazon.S3;
using Amazon.S3.Model;
using BlobDock.Api.Downloads;
using BlobDock.Api.Errors;
using BlobDock.Api.Links;
using BlobDock.Core.Data;
using BlobDock.Core.Storage;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;

namespace BlobDock.Api.Controllers;

[ApiController]
[Route("d")]
public sealed class DownloadController(
    BlobDockDbContext db,
    IAmazonS3 s3,
    IOptions<StorageOptions> storage,
    LinkSigner signer) : ControllerBase
{
    [HttpGet("{id:guid}")]
    [HttpHead("{id:guid}")]
    public async Task<IActionResult> Download(
        Guid id,
        [FromQuery] string? v,
        [FromQuery] string? exp,
        [FromQuery] string? kid,
        [FromQuery] string? sig,
        CancellationToken ct)
    {
        var check = signer.Verify(id, v, exp, kid, sig, out var variant);
        if (check != LinkCheck.Valid)
        {
            return Problems.Result(HttpContext, StatusCodes.Status403Forbidden,
                check == LinkCheck.Expired ? "The link has expired." : "The link is not valid.");
        }

        var file = await db.Files.AsNoTracking().SingleOrDefaultAsync(f => f.Id == id && f.DeletedAt == null, ct);
        if (file is null)
        {
            return Problems.Result(HttpContext, StatusCodes.Status404NotFound, "File not found.");
        }

        if (variant == FileVariant.Original)
        {
            return await SendAsync(new Payload(file.ObjectKey, file.Size, $"\"{file.Sha256}\"", file.ContentType, file.FileName), ct);
        }

        if (file is not { ThumbnailStatus: ThumbnailStatus.Ready, ThumbnailKey: { } key, ThumbnailSize: { } size, ThumbnailSha256: { } sha256 })
        {
            return Problems.Result(HttpContext, StatusCodes.Status404NotFound, "Thumbnail not found.");
        }

        var name = $"{Path.GetFileNameWithoutExtension(file.FileName)}.webp";
        return await SendAsync(new Payload(key, size, $"\"{sha256}\"", "image/webp", name), ct);
    }

    private async Task<IActionResult> SendAsync(Payload download, CancellationToken ct)
    {
        var (kind, range) = HttpRange.Parse(Request.Headers.Range, download.Size);
        if (kind != RangeKind.None && Request.Headers.IfRange is { Count: > 0 } ifRange && ifRange != download.ETag)
        {
            kind = RangeKind.None;
        }

        if (kind == RangeKind.Unsatisfiable)
        {
            Response.Headers.ContentRange = $"bytes */{download.Size}";
            return Problems.Result(HttpContext, StatusCodes.Status416RangeNotSatisfiable, "The range is outside the file.",
                $"The file has {download.Size} bytes.");
        }

        if (kind == RangeKind.None)
        {
            range = new HttpRange(0, download.Size - 1);
        }

        GetObjectResponse? stored = null;
        if (!HttpMethods.IsHead(Request.Method))
        {
            try
            {
                stored = await s3.GetObjectAsync(new GetObjectRequest
                {
                    BucketName = storage.Value.Bucket,
                    Key = download.ObjectKey,
                    ByteRange = kind == RangeKind.Satisfiable ? new ByteRange(range.From, range.To) : null
                }, ct);
            }
            catch (AmazonS3Exception exception) when (exception.StatusCode == HttpStatusCode.NotFound)
            {
                return Problems.Result(HttpContext, StatusCodes.Status404NotFound, "File not found.");
            }
        }

        using (stored)
        {
            var disposition = new ContentDispositionHeaderValue("attachment");
            disposition.SetHttpFileName(download.FileName);

            Response.StatusCode = kind == RangeKind.Satisfiable ? StatusCodes.Status206PartialContent : StatusCodes.Status200OK;
            Response.ContentType = download.ContentType;
            Response.ContentLength = range.Length;
            Response.Headers.AcceptRanges = "bytes";
            Response.Headers.ETag = download.ETag;
            Response.Headers.ContentDisposition = disposition.ToString();
            Response.Headers.CacheControl = "private, no-store";
            Response.Headers.XContentTypeOptions = "nosniff";
            if (kind == RangeKind.Satisfiable)
            {
                Response.Headers.ContentRange = $"bytes {range.From}-{range.To}/{download.Size}";
            }

            if (stored is not null)
            {
                await stored.ResponseStream.CopyToAsync(Response.Body, ct);
            }
        }

        return new EmptyResult();
    }

    private sealed record Payload(string ObjectKey, long Size, string ETag, string ContentType, string FileName);
}
