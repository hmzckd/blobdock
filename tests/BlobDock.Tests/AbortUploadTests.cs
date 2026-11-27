using System.Net;
using Amazon.S3;
using Amazon.S3.Model;
using BlobDock.Core.Data;
using Microsoft.EntityFrameworkCore;
using static BlobDock.Tests.Uploads;

namespace BlobDock.Tests;

public sealed class AbortUploadTests(BlobDockApp app)
{
    private readonly HttpClient _client = app.CreateApiClient();

    [Fact]
    public async Task Aborting_marks_the_upload_and_cancels_the_storage_upload()
    {
        var upload = await _client.StartAsync(7 * MiB);
        await _client.PutPartAsync(upload.UploadId, 1, RandomBytes(5 * MiB));

        var response = await _client.DeleteAsync($"/api/uploads/{upload.UploadId}", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(UploadStatus.Aborted, (await _client.GetUploadAsync(upload.UploadId)).Status);

        await using var db = app.CreateDbContext();
        var row = await db.Uploads.SingleAsync(u => u.Id == upload.UploadId, TestContext.Current.CancellationToken);
        var error = await Assert.ThrowsAnyAsync<AmazonS3Exception>(() => app.S3.ListPartsAsync(new ListPartsRequest
        {
            BucketName = BlobDockApp.Bucket,
            Key = row.ObjectKey,
            UploadId = row.S3UploadId
        }, TestContext.Current.CancellationToken));
        Assert.Equal(HttpStatusCode.NotFound, error.StatusCode);
    }

    [Fact]
    public async Task Aborting_twice_gets_409()
    {
        var upload = await _client.StartAsync(1000);
        await _client.DeleteAsync($"/api/uploads/{upload.UploadId}", TestContext.Current.CancellationToken);

        var response = await _client.DeleteAsync($"/api/uploads/{upload.UploadId}", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task A_part_after_aborting_gets_409()
    {
        var upload = await _client.StartAsync(1000);
        await _client.DeleteAsync($"/api/uploads/{upload.UploadId}", TestContext.Current.CancellationToken);

        var response = await _client.PutPartAsync(upload.UploadId, 1, RandomBytes(1000));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task Aborting_an_unknown_upload_gets_404()
    {
        var response = await _client.DeleteAsync($"/api/uploads/{Guid.NewGuid()}", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
