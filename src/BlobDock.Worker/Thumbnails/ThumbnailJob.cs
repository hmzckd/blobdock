using System.Security.Cryptography;
using Amazon.S3;
using Amazon.S3.Model;
using BlobDock.Core.Data;
using BlobDock.Core.Storage;
using BlobDock.Core.Thumbnails;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SkiaSharp;

namespace BlobDock.Worker.Thumbnails;

public sealed class ThumbnailJob(
    BlobDockDbContext db,
    IAmazonS3 s3,
    IOptions<StorageOptions> storage,
    IOptions<ThumbnailOptions> options,
    ILogger<ThumbnailJob> logger) : IThumbnailJob
{
    public async Task GenerateAsync(Guid fileId, CancellationToken cancellationToken)
    {
        var file = await db.Files.SingleOrDefaultAsync(f => f.Id == fileId, cancellationToken);
        if (file is null || file.DeletedAt is not null || file.ThumbnailStatus != ThumbnailStatus.Pending)
        {
            return;
        }

        var header = await ReadAsync(file.ObjectKey, new ByteRange(0, ImageSignature.HeaderLength - 1), cancellationToken);
        var format = ImageSignature.Detect(header);
        if (format is null)
        {
            await FinishAsync(file, ThumbnailStatus.None, "not an image", cancellationToken);
            return;
        }

        if (file.Size > options.Value.MaxSourceBytes)
        {
            await FinishAsync(file, ThumbnailStatus.Failed, $"{format} is larger than {options.Value.MaxSourceBytes} bytes", cancellationToken);
            return;
        }

        var source = await ReadAsync(file.ObjectKey, null, cancellationToken);
        var thumbnail = Render(source, out var reason);
        if (thumbnail is null)
        {
            await FinishAsync(file, ThumbnailStatus.Failed, reason, cancellationToken);
            return;
        }

        var key = $"thumbnails/{file.Id}.webp";
        await s3.PutObjectAsync(new PutObjectRequest
        {
            BucketName = storage.Value.Bucket,
            Key = key,
            ContentType = "image/webp",
            InputStream = new MemoryStream(thumbnail)
        }, cancellationToken);

        file.ThumbnailKey = key;
        file.ThumbnailSize = thumbnail.Length;
        file.ThumbnailSha256 = Convert.ToHexStringLower(SHA256.HashData(thumbnail));
        await FinishAsync(file, ThumbnailStatus.Ready, $"{thumbnail.Length} bytes", cancellationToken);
    }

    private byte[]? Render(byte[] source, out string reason)
    {
        using var codec = SKCodec.Create(new SKMemoryStream(source));
        if (codec is null)
        {
            reason = "the image cannot be read";
            return null;
        }

        var (width, height) = (codec.Info.Width, codec.Info.Height);
        if ((long)width * height > options.Value.MaxPixels)
        {
            reason = $"{width}x{height} is more than {options.Value.MaxPixels} pixels";
            return null;
        }

        using var original = SKBitmap.Decode(codec);
        if (original is null)
        {
            reason = "the image cannot be decoded";
            return null;
        }

        var targetWidth = Math.Min(options.Value.Width, width);
        var targetHeight = Math.Max(1, (int)Math.Round((double)height * targetWidth / width));
        using var resized = original.Resize(
            new SKImageInfo(targetWidth, targetHeight),
            new SKSamplingOptions(SKCubicResampler.Mitchell));
        using var image = SKImage.FromBitmap(resized);
        using var encoded = image.Encode(SKEncodedImageFormat.Webp, options.Value.Quality);

        reason = "";
        return encoded.ToArray();
    }

    private async Task<byte[]> ReadAsync(string key, ByteRange? range, CancellationToken cancellationToken)
    {
        using var response = await s3.GetObjectAsync(new GetObjectRequest
        {
            BucketName = storage.Value.Bucket,
            Key = key,
            ByteRange = range
        }, cancellationToken);
        using var buffer = new MemoryStream();
        await response.ResponseStream.CopyToAsync(buffer, cancellationToken);
        return buffer.ToArray();
    }

    private async Task FinishAsync(StoredFile file, ThumbnailStatus status, string reason, CancellationToken cancellationToken)
    {
        file.ThumbnailStatus = status;
        await db.SaveChangesAsync(cancellationToken);
        logger.LogInformation("Thumbnail for {FileId}: {Status} ({Reason})", file.Id, status, reason);
    }
}
