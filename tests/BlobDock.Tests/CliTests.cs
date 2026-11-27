using System.Collections.Concurrent;
using System.Net;
using BlobDock.Cli;
using static BlobDock.Tests.Uploads;

namespace BlobDock.Tests;

public sealed class CliTests(BlobDockApp app) : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("blobdock-cli-").FullName;
    private static readonly Retry NoWait = new(delay: (_, _) => Task.CompletedTask);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private (BlobDockClient Client, RecordingHandler Recorder) Client(Func<HttpRequestMessage, HttpResponseMessage?>? fault = null)
    {
        var recorder = new RecordingHandler(fault);
        var http = BlobDockApp.WithApiKey(app.Factory.CreateDefaultClient(recorder));
        return (new BlobDockClient(http, NoWait), recorder);
    }

    private string WriteFile(string name, byte[] bytes)
    {
        var path = Path.Combine(_folder, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    [Fact]
    public async Task Upload_sends_every_part_and_completes()
    {
        var bytes = RandomBytes(12 * MiB);
        var path = WriteFile("video.mp4", bytes);
        var (client, recorder) = Client();

        var file = await new Uploader(client, _ => { }).UploadAsync(path, 5 * MiB, 3, TestContext.Current.CancellationToken);

        Assert.Equal(Sha256Of(bytes), file.Sha256);
        Assert.Equal(3, recorder.Parts.Count);
        Assert.False(File.Exists(Uploader.CheckpointPath(path)));
    }

    [Fact]
    public async Task A_stopped_upload_continues_with_only_the_missing_parts()
    {
        var bytes = RandomBytes(16 * MiB);
        var path = WriteFile("big.bin", bytes);
        var (first, _) = Client();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new Uploader(first, _ => { }).UploadAsync(path, 5 * MiB, 1, stop.Token, partUploaded: part =>
            {
                if (part == 2)
                {
                    stop.Cancel();
                }
            }));
        Assert.True(File.Exists(Uploader.CheckpointPath(path)));

        var (second, recorder) = Client();
        var file = await new Uploader(second, _ => { }).UploadAsync(path, 5 * MiB, 4, TestContext.Current.CancellationToken);

        Assert.Equal(Sha256Of(bytes), file.Sha256);
        Assert.Equal([3, 4], recorder.Parts.Order());
    }

    [Fact]
    public async Task A_failing_part_is_retried()
    {
        var path = WriteFile("notes.txt", RandomBytes(1000));
        var failures = 0;
        var (client, recorder) = Client(request =>
            request.Method == HttpMethod.Put && Interlocked.Increment(ref failures) <= 2
                ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                : null);

        var file = await new Uploader(client, _ => { }).UploadAsync(path, 5 * MiB, 1, TestContext.Current.CancellationToken);

        Assert.Equal(1000, file.Size);
        Assert.Equal(3, failures);
        Assert.Single(recorder.Parts);
    }

    [Fact]
    public async Task A_changed_file_starts_a_new_upload()
    {
        var path = WriteFile("draft.txt", RandomBytes(1000));
        var (client, _) = Client();
        var started = await client.StartUploadAsync("draft.txt", 1000, 5 * MiB, "text/plain", TestContext.Current.CancellationToken);
        File.WriteAllText(Uploader.CheckpointPath(path),
            $$"""{"UploadId":"{{started.UploadId}}","Size":999,"LastWriteTimeUtc":"2020-01-01T00:00:00Z","PartSize":5242880,"Sha256":"x"}""");

        var file = await new Uploader(client, _ => { }).UploadAsync(path, 5 * MiB, 1, TestContext.Current.CancellationToken);

        var state = await client.GetUploadAsync(started.UploadId, TestContext.Current.CancellationToken);
        Assert.Equal("IN_PROGRESS", state.Status);
        Assert.NotEqual(Guid.Empty, file.FileId);
    }

    [Fact]
    public async Task A_broken_download_continues_where_it_stopped()
    {
        var bytes = RandomBytes(3000);
        var (client, _) = Client();
        var file = await new Uploader(client, _ => { }).UploadAsync(WriteFile("photo.bin", bytes), 5 * MiB, 1, TestContext.Current.CancellationToken);
        var link = await client.CreateLinkAsync(file.FileId, 600, "original", TestContext.Current.CancellationToken);
        var target = Path.Combine(_folder, "copy.bin");
        File.WriteAllBytes(target, bytes[..1200]);
        File.WriteAllText(Downloader.CheckpointPath(target), $"\"{file.Sha256}\"");
        var recorder = new RecordingHandler(null);

        await new Downloader(app.Factory.CreateDefaultClient(recorder), NoWait, _ => { })
            .DownloadAsync(new Uri(link.Url).PathAndQuery, target, TestContext.Current.CancellationToken);

        Assert.Equal(Sha256Of(bytes), Sha256Of(File.ReadAllBytes(target)));
        Assert.Equal("bytes=1200-", recorder.Ranges.Single());
        Assert.False(File.Exists(Downloader.CheckpointPath(target)));
    }

    [Fact]
    public async Task A_download_of_a_changed_file_starts_again()
    {
        var bytes = RandomBytes(3000);
        var (client, _) = Client();
        var file = await new Uploader(client, _ => { }).UploadAsync(WriteFile("photo.bin", bytes), 5 * MiB, 1, TestContext.Current.CancellationToken);
        var link = await client.CreateLinkAsync(file.FileId, 600, "original", TestContext.Current.CancellationToken);
        var target = Path.Combine(_folder, "copy.bin");
        File.WriteAllBytes(target, RandomBytes(1200));
        File.WriteAllText(Downloader.CheckpointPath(target), "\"an-older-version\"");

        await new Downloader(app.Factory.CreateClient(), NoWait, _ => { })
            .DownloadAsync(new Uri(link.Url).PathAndQuery, target, TestContext.Current.CancellationToken);

        Assert.Equal(Sha256Of(bytes), Sha256Of(File.ReadAllBytes(target)));
    }

    private sealed class RecordingHandler(Func<HttpRequestMessage, HttpResponseMessage?>? fault) : DelegatingHandler
    {
        public ConcurrentBag<int> Parts { get; } = [];
        public ConcurrentBag<string> Ranges { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (fault?.Invoke(request) is { } failed)
            {
                return failed;
            }

            if (request.Headers.Range is { } range)
            {
                Ranges.Add(range.ToString());
            }

            var response = await base.SendAsync(request, cancellationToken);
            if (request.Method == HttpMethod.Put && response.IsSuccessStatusCode)
            {
                Parts.Add(int.Parse(request.RequestUri!.Segments[^1]));
            }

            return response;
        }
    }
}
