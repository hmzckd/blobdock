using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Amazon.S3;
using BlobDock.Api.Contracts;
using BlobDock.Core.Data;
using BlobDock.Core.Thumbnails;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static BlobDock.Tests.Uploads;

namespace BlobDock.Tests;

public sealed class CompleteUploadTests(BlobDockApp app)
{
    private readonly HttpClient _client = app.CreateApiClient();

    [Fact]
    public async Task Completing_joins_the_parts_into_one_object()
    {
        var (upload, bytes) = await _client.UploadAllPartsAsync(12 * MiB);

        var response = await _client.CompleteAsync(upload.UploadId, Sha256Of(bytes));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var file = await response.Content.ReadFromJsonAsync<CompleteUploadResponse>(Json, TestContext.Current.CancellationToken);
        Assert.Equal($"/api/files/{file!.FileId}", response.Headers.Location?.OriginalString);
        Assert.Equal(12 * MiB, file.Size);

        using var stored = await app.S3.GetObjectAsync(BlobDockApp.Bucket, $"files/{file.FileId}", TestContext.Current.CancellationToken);
        using var copy = new MemoryStream();
        await stored.ResponseStream.CopyToAsync(copy, TestContext.Current.CancellationToken);
        Assert.Equal(Sha256Of(bytes), Sha256Of(copy.ToArray()));
    }

    [Fact]
    public async Task A_completed_upload_points_to_its_file()
    {
        var (file, bytes) = await _client.UploadFileAsync(1000, fileName: "notes.txt", contentType: "text/plain");

        await using var db = app.CreateDbContext();
        var stored = await db.Files.SingleAsync(f => f.Id == file.FileId, TestContext.Current.CancellationToken);
        var upload = await db.Uploads.SingleAsync(u => u.FileId == file.FileId, TestContext.Current.CancellationToken);

        Assert.Equal("notes.txt", stored.FileName);
        Assert.Equal("text/plain", stored.ContentType);
        Assert.Equal(Sha256Of(bytes), stored.Sha256);
        Assert.Equal(ThumbnailStatus.Pending, stored.ThumbnailStatus);
        Assert.Equal(UploadStatus.Completed, upload.Status);
        Assert.Equal(file.FileId, (await _client.GetUploadAsync(upload.Id)).FileId);
    }

    [Fact]
    public async Task Completing_with_a_missing_part_gets_409_with_the_missing_numbers()
    {
        var upload = await _client.StartAsync(12 * MiB);
        await _client.PutPartAsync(upload.UploadId, 2, RandomBytes(5 * MiB));

        var response = await _client.CompleteAsync(upload.UploadId, new string('a', 64));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        Assert.Equal([1, 3], problem.GetProperty("missingParts").EnumerateArray().Select(e => e.GetInt32()));
        Assert.Equal(UploadStatus.InProgress, (await _client.GetUploadAsync(upload.UploadId)).Status);
    }

    [Fact]
    public async Task A_wrong_file_checksum_gets_422_aborts_the_upload_and_removes_the_object()
    {
        var (upload, _) = await _client.UploadAllPartsAsync(1000);

        var response = await _client.CompleteAsync(upload.UploadId, new string('a', 64));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var state = await _client.GetUploadAsync(upload.UploadId);
        Assert.Equal(UploadStatus.Aborted, state.Status);

        await using var db = app.CreateDbContext();
        var key = (await db.Uploads.SingleAsync(u => u.Id == upload.UploadId, TestContext.Current.CancellationToken)).ObjectKey;
        var error = await Assert.ThrowsAnyAsync<AmazonS3Exception>(() =>
            app.S3.GetObjectAsync(BlobDockApp.Bucket, key, TestContext.Current.CancellationToken));
        Assert.Equal(HttpStatusCode.NotFound, error.StatusCode);
    }

    [Fact]
    public async Task Completing_twice_gets_409_the_second_time()
    {
        var (upload, bytes) = await _client.UploadAllPartsAsync(1000);
        await _client.CompleteAsync(upload.UploadId, Sha256Of(bytes));

        var response = await _client.CompleteAsync(upload.UploadId, Sha256Of(bytes));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task A_part_after_completion_gets_409()
    {
        var (file, _) = await _client.UploadFileAsync(1000);
        await using var db = app.CreateDbContext();
        var upload = await db.Uploads.SingleAsync(u => u.FileId == file.FileId, TestContext.Current.CancellationToken);

        var response = await _client.PutPartAsync(upload.Id, 1, RandomBytes(1000));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task A_checksum_that_is_not_hex_gets_400()
    {
        var (upload, _) = await _client.UploadAllPartsAsync(1000);

        var response = await _client.CompleteAsync(upload.UploadId, "not-a-hash");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Completing_an_unknown_upload_gets_404()
    {
        var response = await _client.CompleteAsync(Guid.NewGuid(), new string('a', 64));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task A_client_that_disconnects_during_complete_does_not_leave_the_upload_half_done()
    {
        var (upload, bytes) = await _client.UploadAllPartsAsync(32 * MiB, partSize: 16 * MiB);
        using var disconnect = new CancellationTokenSource();

        var request = _client.PostAsJsonAsync(
            $"/api/uploads/{upload.UploadId}/complete", new CompleteUploadRequest(Sha256Of(bytes)), disconnect.Token);
        var status = UploadStatus.InProgress;
        for (var i = 0; i < 1000 && status == UploadStatus.InProgress; i++)
        {
            status = (await _client.GetUploadAsync(upload.UploadId)).Status;
        }

        disconnect.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request);

        for (var i = 0; i < 100 && status == UploadStatus.Completing; i++)
        {
            await Task.Delay(100, TestContext.Current.CancellationToken);
            status = (await _client.GetUploadAsync(upload.UploadId)).Status;
        }

        Assert.Equal(UploadStatus.Completed, status);
    }

    [Fact]
    public async Task Completing_schedules_a_thumbnail()
    {
        var scheduler = new RecordingThumbnailScheduler();
        await using var factory = app.CreateFactory(builder =>
            builder.ConfigureTestServices(services => services.AddSingleton<IThumbnailScheduler>(scheduler)));
        var client = BlobDockApp.WithApiKey(factory.CreateClient());

        var (file, _) = await client.UploadFileAsync(1000);

        Assert.Equal([file.FileId], scheduler.Scheduled);
    }
}
