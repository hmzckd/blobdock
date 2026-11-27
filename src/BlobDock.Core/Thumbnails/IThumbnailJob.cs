using Hangfire;

namespace BlobDock.Core.Thumbnails;

public interface IThumbnailJob
{
    [AutomaticRetry(Attempts = 3)]
    Task GenerateAsync(Guid fileId, CancellationToken cancellationToken);
}
