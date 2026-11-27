using System.Net;
using Amazon.S3;
using Amazon.S3.Model;
using BlobDock.Core.Data;
using BlobDock.Worker.Maintenance;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using static BlobDock.Tests.Uploads;

namespace BlobDock.Tests;

[Collection(RunsAlone.Name)]
public sealed class MaintenanceTests(BlobDockApp app)
{
    private readonly HttpClient _client = app.CreateApiClient();

    private (WebApplicationFactory<Program> Factory, HttpClient Client) WithClock(FakeTimeProvider clock)
    {
        var factory = app.CreateFactory(builder =>
            builder.ConfigureTestServices(services => services.AddSingleton<TimeProvider>(clock)));
        return (factory, BlobDockApp.WithApiKey(factory.CreateClient()));
    }

    private async Task<Upload> UploadRowAsync(Guid id)
    {
        await using var db = app.CreateDbContext();
        return await db.Uploads.SingleAsync(u => u.Id == id, TestContext.Current.CancellationToken);
    }

    private async Task<StoredFile> FileRowAsync(Guid id)
    {
        await using var db = app.CreateDbContext();
        return await db.Files.SingleAsync(f => f.Id == id, TestContext.Current.CancellationToken);
    }

    private Task<AmazonS3Exception> AssertNoObjectAsync(string key) =>
        Assert.ThrowsAnyAsync<AmazonS3Exception>(() =>
            app.S3.GetObjectMetadataAsync(BlobDockApp.Bucket, key, TestContext.Current.CancellationToken));

    [Fact]
    public async Task Uploads_past_their_expiry_are_expired_and_their_parts_removed()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow.AddYears(1));
        var (factory, client) = WithClock(clock);
        await using var _ = factory;
        var old = await client.StartAsync(7 * MiB);
        await client.PutPartAsync(old.UploadId, 1, RandomBytes(5 * MiB));
        clock.Advance(TimeSpan.FromHours(23));
        var fresh = await client.StartAsync(1000);

        clock.Advance(TimeSpan.FromHours(1));
        var expired = await app.RunMaintenanceAsync(jobs => jobs.ExpireUploadsAsync(TestContext.Current.CancellationToken), clock);

        Assert.True(expired >= 1);
        var row = await UploadRowAsync(old.UploadId);
        Assert.Equal(UploadStatus.Expired, row.Status);
        Assert.Equal(UploadStatus.InProgress, (await UploadRowAsync(fresh.UploadId)).Status);
        var error = await Assert.ThrowsAnyAsync<AmazonS3Exception>(() => app.S3.ListPartsAsync(new ListPartsRequest
        {
            BucketName = BlobDockApp.Bucket,
            Key = row.ObjectKey,
            UploadId = row.S3UploadId
        }, TestContext.Current.CancellationToken));
        Assert.Equal(HttpStatusCode.NotFound, error.StatusCode);
    }

    [Fact]
    public async Task An_upload_stuck_in_completing_is_expired_and_its_joined_object_removed()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow.AddYears(2));
        var (factory, client) = WithClock(clock);
        await using var _ = factory;
        var (upload, _) = await client.UploadAllPartsAsync(1000);
        var row = await UploadRowAsync(upload.UploadId);
        await app.S3.CompleteMultipartUploadAsync(new CompleteMultipartUploadRequest
        {
            BucketName = BlobDockApp.Bucket,
            Key = row.ObjectKey,
            UploadId = row.S3UploadId,
            PartETags = [new PartETag(1, await EtagAsync(upload.UploadId))]
        }, TestContext.Current.CancellationToken);
        await using (var db = app.CreateDbContext())
        {
            await db.Uploads.Where(u => u.Id == upload.UploadId)
                .ExecuteUpdateAsync(set => set.SetProperty(u => u.Status, UploadStatus.Completing), TestContext.Current.CancellationToken);
        }

        clock.Advance(TimeSpan.FromHours(25));
        await app.RunMaintenanceAsync(jobs => jobs.ExpireUploadsAsync(TestContext.Current.CancellationToken), clock);

        Assert.Equal(UploadStatus.Expired, (await UploadRowAsync(upload.UploadId)).Status);
        await AssertNoObjectAsync(row.ObjectKey);
    }

    private async Task<string> EtagAsync(Guid uploadId)
    {
        await using var db = app.CreateDbContext();
        return (await db.UploadParts.SingleAsync(p => p.UploadId == uploadId, TestContext.Current.CancellationToken)).ETag;
    }

    [Fact]
    public async Task Deleting_a_file_hides_it_at_once_and_the_purge_removes_its_objects()
    {
        var image = TestImages.Create(400, 300);
        var (file, _) = await _client.UploadFileAsync(image.Length, fileName: "a.png", contentType: "image/png", bytes: image);
        await app.RunThumbnailJobAsync(file.FileId);
        var stored = await FileRowAsync(file.FileId);

        var delete = await _client.DeleteAsync($"/api/files/{file.FileId}", TestContext.Current.CancellationToken);
        var get = await _client.GetAsync($"/api/files/{file.FileId}", TestContext.Current.CancellationToken);
        var again = await _client.DeleteAsync($"/api/files/{file.FileId}", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, get.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
        Assert.NotNull(await app.S3.GetObjectMetadataAsync(BlobDockApp.Bucket, stored.ObjectKey, TestContext.Current.CancellationToken));

        await app.RunMaintenanceAsync(jobs => jobs.PurgeDeletedFilesAsync(TestContext.Current.CancellationToken));

        Assert.NotNull((await FileRowAsync(file.FileId)).ObjectDeletedAt);
        await AssertNoObjectAsync(stored.ObjectKey);
        await AssertNoObjectAsync(stored.ThumbnailKey!);
    }

    [Fact]
    public async Task Deleting_an_unknown_file_gets_404()
    {
        var response = await _client.DeleteAsync($"/api/files/{Guid.NewGuid()}", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Thumbnails_still_pending_after_ten_minutes_are_queued_again()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow.AddYears(3));
        var (factory, client) = WithClock(clock);
        await using var _ = factory;
        var (waiting, _) = await client.UploadFileAsync(1000);
        var (deleted, _) = await client.UploadFileAsync(1000);
        await client.DeleteAsync($"/api/files/{deleted.FileId}", TestContext.Current.CancellationToken);
        clock.Advance(TimeSpan.FromMinutes(9));
        var (recent, _) = await client.UploadFileAsync(1000);

        clock.Advance(TimeSpan.FromMinutes(2));
        var scheduler = new RecordingThumbnailScheduler();
        await app.RunMaintenanceAsync(jobs => jobs.RequeueThumbnailsAsync(TestContext.Current.CancellationToken), clock, scheduler);

        Assert.Contains(waiting.FileId, scheduler.Scheduled);
        Assert.DoesNotContain(deleted.FileId, scheduler.Scheduled);
        Assert.DoesNotContain(recent.FileId, scheduler.Scheduled);
    }
}
