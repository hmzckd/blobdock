using Hangfire;

namespace BlobDock.Core.Thumbnails;

public interface IThumbnailScheduler
{
    void Schedule(Guid fileId);
}

public sealed class HangfireThumbnailScheduler(IBackgroundJobClient jobs) : IThumbnailScheduler
{
    public void Schedule(Guid fileId) =>
        jobs.Enqueue<IThumbnailJob>(job => job.GenerateAsync(fileId, CancellationToken.None));
}
