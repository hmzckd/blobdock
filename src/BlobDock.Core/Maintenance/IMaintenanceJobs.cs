using Hangfire;

namespace BlobDock.Core.Maintenance;

public interface IMaintenanceJobs
{
    public const string ExpireUploads = "expire-uploads";
    public const string PurgeDeletedFiles = "purge-deleted-files";
    public const string RequeueThumbnails = "requeue-thumbnails";

    [DisableConcurrentExecution(timeoutInSeconds: 600)]
    Task<int> ExpireUploadsAsync(CancellationToken cancellationToken);

    [DisableConcurrentExecution(timeoutInSeconds: 600)]
    Task<int> PurgeDeletedFilesAsync(CancellationToken cancellationToken);

    [DisableConcurrentExecution(timeoutInSeconds: 600)]
    Task<int> RequeueThumbnailsAsync(CancellationToken cancellationToken);
}
