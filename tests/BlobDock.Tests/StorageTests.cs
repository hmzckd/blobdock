using System.Text;
using Amazon.S3.Model;
using Amazon.S3.Util;
using Microsoft.EntityFrameworkCore;

namespace BlobDock.Tests;

public sealed class StorageTests(BlobDockApp app)
{
    [Fact]
    public async Task Startup_creates_the_bucket()
    {
        Assert.True(await AmazonS3Util.DoesS3BucketExistV2Async(app.S3, BlobDockApp.Bucket));
    }

    [Fact]
    public async Task An_object_can_be_written_and_read_back()
    {
        var ct = TestContext.Current.CancellationToken;
        var key = $"tests/{Guid.NewGuid()}";

        await app.S3.PutObjectAsync(new PutObjectRequest
        {
            BucketName = BlobDockApp.Bucket,
            Key = key,
            ContentBody = "hello blobdock"
        }, ct);

        using var response = await app.S3.GetObjectAsync(BlobDockApp.Bucket, key, ct);
        using var reader = new StreamReader(response.ResponseStream, Encoding.UTF8);
        Assert.Equal("hello blobdock", await reader.ReadToEndAsync(ct));
    }

    [Fact]
    public async Task Startup_applies_the_migrations()
    {
        await using var db = app.CreateDbContext();

        var tables = await db.Database
            .SqlQueryRaw<string>("SELECT table_name AS \"Value\" FROM information_schema.tables WHERE table_schema = 'public'")
            .ToListAsync(TestContext.Current.CancellationToken);

        Assert.Contains("uploads", tables);
        Assert.Contains("upload_parts", tables);
        Assert.Contains("files", tables);
    }
}
