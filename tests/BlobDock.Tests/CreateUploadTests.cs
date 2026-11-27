using System.Net;
using System.Net.Http.Json;
using Amazon.S3.Model;
using BlobDock.Api.Contracts;
using BlobDock.Core.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using static BlobDock.Tests.Uploads;

namespace BlobDock.Tests;

public sealed class CreateUploadTests(BlobDockApp app)
{
    private readonly HttpClient _client = app.CreateApiClient();

    [Fact]
    public async Task Creating_an_upload_returns_201_with_the_part_count()
    {
        var response = await _client.PostAsJsonAsync(
            "/api/uploads",
            new CreateUploadRequest("video.mp4", 12 * MiB, 5 * MiB, "video/mp4"),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<CreateUploadResponse>(TestContext.Current.CancellationToken);
        Assert.Equal(3, body!.PartCount);
        Assert.Equal(5 * MiB, body.PartSize);
        Assert.Equal($"/api/uploads/{body.UploadId}", response.Headers.Location?.AbsolutePath);
    }

    [Fact]
    public async Task A_new_upload_has_every_part_missing()
    {
        var created = await _client.StartAsync(12 * MiB);

        var upload = await _client.GetUploadAsync(created.UploadId);

        Assert.Equal(UploadStatus.InProgress, upload.Status);
        Assert.Empty(upload.ReceivedParts);
        Assert.Equal([1, 2, 3], upload.MissingParts);
        Assert.Null(upload.FileId);
    }

    [Fact]
    public async Task The_status_is_returned_and_stored_as_upper_snake_case_text()
    {
        var created = await _client.StartAsync(1024);

        var json = await _client.GetStringAsync($"/api/uploads/{created.UploadId}", TestContext.Current.CancellationToken);
        Assert.Contains("\"status\":\"IN_PROGRESS\"", json);

        await using var db = app.CreateDbContext();
        var stored = await db.Database
            .SqlQuery<string>($"SELECT status AS \"Value\" FROM uploads WHERE id = {created.UploadId}")
            .SingleAsync(TestContext.Current.CancellationToken);
        Assert.Equal("IN_PROGRESS", stored);
    }

    [Fact]
    public async Task Creating_an_upload_starts_a_multipart_upload_in_storage()
    {
        var created = await _client.StartAsync(1024);

        await using var db = app.CreateDbContext();
        var upload = await db.Uploads.SingleAsync(u => u.Id == created.UploadId, TestContext.Current.CancellationToken);
        var parts = await app.S3.ListPartsAsync(new ListPartsRequest
        {
            BucketName = BlobDockApp.Bucket,
            Key = upload.ObjectKey,
            UploadId = upload.S3UploadId
        }, TestContext.Current.CancellationToken);

        Assert.Empty(parts.Parts ?? []);
        Assert.Equal($"files/{upload.FileId}", upload.ObjectKey);
        Assert.Equal("application/pdf", upload.ContentType);
    }

    [Fact]
    public async Task A_missing_content_type_becomes_octet_stream()
    {
        var created = await _client.StartAsync(1024, contentType: null);

        var upload = await _client.GetUploadAsync(created.UploadId);

        Assert.Equal("application/octet-stream", upload.ContentType);
    }

    [Fact]
    public async Task An_upload_expires_24_hours_after_it_was_created()
    {
        var before = DateTimeOffset.UtcNow;
        var created = await _client.StartAsync(1024);

        Assert.InRange(created.ExpiresAt, before.AddHours(24).AddSeconds(-1), DateTimeOffset.UtcNow.AddHours(24).AddSeconds(1));
    }

    [Theory]
    [InlineData("a.bin", 0, 5 * MiB, null, "Size")]
    [InlineData("a.bin", 5L * 1024 * MiB + 1, 64 * MiB, null, "Size")]
    [InlineData("a.bin", 10 * MiB, 4 * MiB, null, "PartSize")]
    [InlineData("a.bin", 10 * MiB, 64 * MiB + 1, null, "PartSize")]
    [InlineData("a.bin", 5L * 1024 * MiB, 5 * MiB, null, "PartSize")]
    [InlineData("../etc/passwd", 1024, 5 * MiB, null, "FileName")]
    [InlineData("", 1024, 5 * MiB, null, "FileName")]
    [InlineData("a.bin", 1024, 5 * MiB, "not a media type", "ContentType")]
    public async Task Invalid_requests_get_400_with_the_field_name(
        string fileName, long size, int partSize, string? contentType, string field)
    {
        var response = await _client.PostAsJsonAsync(
            "/api/uploads",
            new CreateUploadRequest(fileName, size, partSize, contentType),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>(TestContext.Current.CancellationToken);
        Assert.Contains(problem!.Errors.Keys, key => key.Equals(field, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task An_unknown_upload_gets_404()
    {
        var response = await _client.GetAsync($"/api/uploads/{Guid.NewGuid()}", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }
}
