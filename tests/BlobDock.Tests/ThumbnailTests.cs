using System.Net;
using System.Net.Http.Json;
using Amazon.S3;
using BlobDock.Api.Contracts;
using BlobDock.Core.Data;
using BlobDock.Worker;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using SkiaSharp;
using static BlobDock.Tests.Uploads;

namespace BlobDock.Tests;

public sealed class ThumbnailTests(BlobDockApp app)
{
    private readonly HttpClient _client = app.CreateApiClient();

    private async Task<StoredFile> FileAsync(Guid fileId)
    {
        await using var db = app.CreateDbContext();
        return await db.Files.SingleAsync(f => f.Id == fileId, TestContext.Current.CancellationToken);
    }

    private async Task<byte[]> ObjectAsync(string key)
    {
        using var response = await app.S3.GetObjectAsync(BlobDockApp.Bucket, key, TestContext.Current.CancellationToken);
        using var copy = new MemoryStream();
        await response.ResponseStream.CopyToAsync(copy, TestContext.Current.CancellationToken);
        return copy.ToArray();
    }

    private async Task<Guid> UploadAsync(byte[] bytes, string fileName = "photo.png", string contentType = "image/png")
    {
        var (file, _) = await _client.UploadFileAsync(bytes.Length, fileName: fileName, contentType: contentType, bytes: bytes);
        return file.FileId;
    }

    [Theory]
    [InlineData(1024, 768, SKEncodedImageFormat.Png, 256, 192)]
    [InlineData(400, 1200, SKEncodedImageFormat.Jpeg, 256, 768)]
    [InlineData(100, 50, SKEncodedImageFormat.Png, 100, 50)]
    public async Task An_image_gets_a_webp_thumbnail_256_pixels_wide_at_most(
        int width, int height, SKEncodedImageFormat format, int expectedWidth, int expectedHeight)
    {
        var fileId = await UploadAsync(TestImages.Create(width, height, format));

        await app.RunThumbnailJobAsync(fileId);

        var file = await FileAsync(fileId);
        Assert.Equal(ThumbnailStatus.Ready, file.ThumbnailStatus);
        Assert.Equal($"thumbnails/{fileId}.webp", file.ThumbnailKey);
        var thumbnail = await ObjectAsync(file.ThumbnailKey!);
        Assert.Equal(thumbnail.Length, file.ThumbnailSize);
        Assert.Equal(Sha256Of(thumbnail), file.ThumbnailSha256);
        Assert.Equal((expectedWidth, expectedHeight, SKEncodedImageFormat.Webp), TestImages.Inspect(thumbnail));
    }

    [Fact]
    public async Task A_file_that_is_not_an_image_gets_no_thumbnail()
    {
        var fileId = await UploadAsync(RandomBytes(5000), "data.bin", "application/octet-stream");

        await app.RunThumbnailJobAsync(fileId);

        Assert.Equal(ThumbnailStatus.None, (await FileAsync(fileId)).ThumbnailStatus);
    }

    [Fact]
    public async Task A_program_that_claims_to_be_a_png_gets_no_thumbnail()
    {
        var exe = "MZ"u8.ToArray().Concat(RandomBytes(5000)).ToArray();
        var fileId = await UploadAsync(exe, "photo.png", "image/png");

        await app.RunThumbnailJobAsync(fileId);

        var file = await FileAsync(fileId);
        Assert.Equal(ThumbnailStatus.None, file.ThumbnailStatus);
        await Assert.ThrowsAnyAsync<AmazonS3Exception>(() => ObjectAsync($"thumbnails/{fileId}.webp"));
    }

    [Fact]
    public async Task A_broken_image_fails()
    {
        var broken = TestImages.Create(64, 64)[..40];
        var fileId = await UploadAsync(broken);

        await app.RunThumbnailJobAsync(fileId);

        Assert.Equal(ThumbnailStatus.Failed, (await FileAsync(fileId)).ThumbnailStatus);
    }

    [Fact]
    public async Task An_image_with_too_many_pixels_fails_before_it_is_decoded()
    {
        var fileId = await UploadAsync(TestImages.Create(1024, 768));

        await app.RunThumbnailJobAsync(fileId, options => options.MaxPixels = 100_000);

        Assert.Equal(ThumbnailStatus.Failed, (await FileAsync(fileId)).ThumbnailStatus);
    }

    [Fact]
    public async Task An_image_file_that_is_too_large_fails_before_it_is_downloaded()
    {
        var image = TestImages.Create(256, 256);
        var fileId = await UploadAsync(image);

        await app.RunThumbnailJobAsync(fileId, options => options.MaxSourceBytes = image.Length - 1);

        Assert.Equal(ThumbnailStatus.Failed, (await FileAsync(fileId)).ThumbnailStatus);
    }

    [Fact]
    public async Task Running_the_job_twice_does_nothing_the_second_time()
    {
        var fileId = await UploadAsync(TestImages.Create(300, 300));
        await app.RunThumbnailJobAsync(fileId);
        var first = await FileAsync(fileId);

        await app.RunThumbnailJobAsync(fileId);

        Assert.Equal(first.ThumbnailSha256, (await FileAsync(fileId)).ThumbnailSha256);
    }

    [Fact]
    public async Task A_deleted_file_is_skipped()
    {
        var fileId = await UploadAsync(TestImages.Create(300, 300));
        await using (var db = app.CreateDbContext())
        {
            await db.Files.Where(f => f.Id == fileId)
                .ExecuteUpdateAsync(set => set.SetProperty(f => f.DeletedAt, DateTimeOffset.UtcNow), TestContext.Current.CancellationToken);
        }

        await app.RunThumbnailJobAsync(fileId);

        Assert.Equal(ThumbnailStatus.Pending, (await FileAsync(fileId)).ThumbnailStatus);
    }

    [Fact]
    public async Task A_ready_thumbnail_can_be_downloaded_through_a_signed_link()
    {
        var fileId = await UploadAsync(TestImages.Create(800, 600), "holiday.png");
        await app.RunThumbnailJobAsync(fileId);

        var linkResponse = await _client.PostAsJsonAsync($"/api/files/{fileId}/links", new CreateLinkRequest(null, "thumbnail"),
            TestContext.Current.CancellationToken);
        var link = await linkResponse.Content.ReadFromJsonAsync<LinkResponse>(TestContext.Current.CancellationToken);
        var download = await app.CreateClient().GetAsync(new Uri(link!.Url).PathAndQuery, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        Assert.Equal("image/webp", download.Content.Headers.ContentType?.MediaType);
        Assert.Equal("holiday.webp", download.Content.Headers.ContentDisposition?.FileName?.Trim('"'));
        var bytes = await download.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken);
        Assert.Equal(await ObjectAsync($"thumbnails/{fileId}.webp"), bytes);
    }

    [Fact]
    public async Task The_worker_picks_up_the_job_that_the_api_queued()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration.AddInMemoryCollection(app.Settings);
        builder.Services.AddBlobDockWorker(builder.Configuration);
        using var worker = builder.Build();
        await worker.StartAsync(TestContext.Current.CancellationToken);

        try
        {
            var fileId = await UploadAsync(TestImages.Create(640, 480));

            var status = ThumbnailStatus.Pending;
            var deadline = DateTime.UtcNow.AddSeconds(30);
            while (status == ThumbnailStatus.Pending && DateTime.UtcNow < deadline)
            {
                await Task.Delay(200, TestContext.Current.CancellationToken);
                var file = await _client.GetFromJsonAsync<FileResponse>($"/api/files/{fileId}", Json, TestContext.Current.CancellationToken);
                status = file!.ThumbnailStatus;
            }

            Assert.Equal(ThumbnailStatus.Ready, status);
        }
        finally
        {
            await worker.StopAsync(TestContext.Current.CancellationToken);
        }
    }
}
