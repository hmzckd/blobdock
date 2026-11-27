using System.Collections.Concurrent;
using BlobDock.Core.Thumbnails;

namespace BlobDock.Tests;

public sealed class RecordingThumbnailScheduler : IThumbnailScheduler
{
    public ConcurrentQueue<Guid> Scheduled { get; } = new();

    public void Schedule(Guid fileId) => Scheduled.Enqueue(fileId);
}
