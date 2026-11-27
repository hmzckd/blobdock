namespace BlobDock.Core.Thumbnails;

public interface IThumbnailScheduler
{
    void Schedule(Guid fileId);
}

public sealed class NoThumbnailScheduler : IThumbnailScheduler
{
    public void Schedule(Guid fileId)
    {
    }
}
