using System.Net;
using BlobDock.Core.Data;
using Microsoft.EntityFrameworkCore;
using static BlobDock.Tests.Uploads;

namespace BlobDock.Tests;

public sealed class ConcurrencyTests(BlobDockApp app)
{
    private readonly HttpClient _client = app.CreateApiClient();

    [Fact]
    public async Task Only_one_of_many_concurrent_completes_wins()
    {
        var (upload, bytes) = await _client.UploadAllPartsAsync(12 * MiB);
        var sha256 = Sha256Of(bytes);

        var responses = await Task.WhenAll(
            Enumerable.Range(0, 10).Select(_ => _client.CompleteAsync(upload.UploadId, sha256)));

        var codes = responses.Select(r => r.StatusCode).ToList();
        Assert.Equal(1, codes.Count(c => c == HttpStatusCode.Created));
        Assert.Equal(9, codes.Count(c => c == HttpStatusCode.Conflict));

        await using var db = app.CreateDbContext();
        var row = await db.Uploads.SingleAsync(u => u.Id == upload.UploadId, TestContext.Current.CancellationToken);
        Assert.Equal(UploadStatus.Completed, row.Status);
        Assert.Equal(1, await db.Files.CountAsync(f => f.Id == row.FileId, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Complete_and_abort_at_the_same_time_leave_one_consistent_result()
    {
        for (var round = 0; round < 5; round++)
        {
            var (upload, bytes) = await _client.UploadAllPartsAsync(12 * MiB);

            var complete = _client.CompleteAsync(upload.UploadId, Sha256Of(bytes));
            var abort = _client.DeleteAsync($"/api/uploads/{upload.UploadId}", TestContext.Current.CancellationToken);
            var (completed, aborted) = (await complete, await abort);

            await using var db = app.CreateDbContext();
            var row = await db.Uploads.SingleAsync(u => u.Id == upload.UploadId, TestContext.Current.CancellationToken);
            var fileExists = await db.Files.AnyAsync(f => f.Id == row.FileId, TestContext.Current.CancellationToken);

            if (completed.StatusCode == HttpStatusCode.Created)
            {
                Assert.Equal(HttpStatusCode.Conflict, aborted.StatusCode);
                Assert.Equal(UploadStatus.Completed, row.Status);
                Assert.True(fileExists);
            }
            else
            {
                Assert.Equal(HttpStatusCode.Conflict, completed.StatusCode);
                Assert.Equal(HttpStatusCode.NoContent, aborted.StatusCode);
                Assert.Equal(UploadStatus.Aborted, row.Status);
                Assert.False(fileExists);
            }
        }
    }
}
