using System.Net;
using Amazon.S3;
using BlobDock.Core.Data;
using BlobDock.Core.Maintenance;
using BlobDock.Core.Storage;
using BlobDock.Core.Thumbnails;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BlobDock.Worker.Maintenance;

public sealed class MaintenanceJobs(
    BlobDockDbContext db,
    IAmazonS3 s3,
    IOptions<StorageOptions> storage,
    IThumbnailScheduler thumbnails,
    TimeProvider time,
    ILogger<MaintenanceJobs> logger) : IMaintenanceJobs
{
    private const int BatchSize = 100;
    public static readonly TimeSpan ThumbnailGracePeriod = TimeSpan.FromMinutes(10);

    public async Task<int> ExpireUploadsAsync(CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var expired = 0;

        while (true)
        {
            var batch = await db.Uploads.AsNoTracking()
                .Where(u => (u.Status == UploadStatus.InProgress || u.Status == UploadStatus.Completing) && u.ExpiresAt <= now)
                .OrderBy(u => u.ExpiresAt)
                .Take(BatchSize)
                .ToListAsync(cancellationToken);

            foreach (var upload in batch)
            {
                var moved = await db.Uploads
                    .Where(u => u.Id == upload.Id && u.Status == upload.Status)
                    .ExecuteUpdateAsync(set => set.SetProperty(u => u.Status, UploadStatus.Expired), cancellationToken);
                if (moved == 0)
                {
                    continue;
                }

                await IgnoreMissingAsync(() => s3.AbortMultipartUploadAsync(
                    storage.Value.Bucket, upload.ObjectKey, upload.S3UploadId, cancellationToken));

                if (upload.Status == UploadStatus.Completing
                    && !await db.Files.AnyAsync(f => f.Id == upload.FileId, cancellationToken))
                {
                    await s3.DeleteObjectAsync(storage.Value.Bucket, upload.ObjectKey, cancellationToken);
                }

                expired++;
            }

            if (batch.Count < BatchSize)
            {
                break;
            }
        }

        logger.LogInformation("Expired {Count} uploads", expired);
        return expired;
    }

    public async Task<int> PurgeDeletedFilesAsync(CancellationToken cancellationToken)
    {
        var purged = 0;

        while (true)
        {
            var batch = await db.Files
                .Where(f => f.DeletedAt != null && f.ObjectDeletedAt == null)
                .OrderBy(f => f.DeletedAt)
                .Take(BatchSize)
                .ToListAsync(cancellationToken);

            foreach (var file in batch)
            {
                await s3.DeleteObjectAsync(storage.Value.Bucket, file.ObjectKey, cancellationToken);
                if (file.ThumbnailKey is not null)
                {
                    await s3.DeleteObjectAsync(storage.Value.Bucket, file.ThumbnailKey, cancellationToken);
                }

                file.ObjectDeletedAt = time.GetUtcNow();
                await db.SaveChangesAsync(cancellationToken);
                purged++;
            }

            if (batch.Count < BatchSize)
            {
                break;
            }
        }

        logger.LogInformation("Purged the objects of {Count} deleted files", purged);
        return purged;
    }

    public async Task<int> RequeueThumbnailsAsync(CancellationToken cancellationToken)
    {
        var cutoff = time.GetUtcNow() - ThumbnailGracePeriod;
        var waiting = await db.Files.AsNoTracking()
            .Where(f => f.ThumbnailStatus == ThumbnailStatus.Pending && f.DeletedAt == null && f.CreatedAt < cutoff)
            .OrderBy(f => f.CreatedAt)
            .Select(f => f.Id)
            .Take(BatchSize * 5)
            .ToListAsync(cancellationToken);

        foreach (var fileId in waiting)
        {
            thumbnails.Schedule(fileId);
        }

        logger.LogInformation("Requeued {Count} thumbnails", waiting.Count);
        return waiting.Count;
    }

    private static async Task IgnoreMissingAsync(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (AmazonS3Exception exception) when (exception.StatusCode == HttpStatusCode.NotFound)
        {
        }
    }
}
