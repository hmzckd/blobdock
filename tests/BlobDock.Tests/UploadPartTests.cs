using System.Net;
using System.Net.Http.Json;
using Amazon.S3.Model;
using BlobDock.Api.Contracts;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using static BlobDock.Tests.Uploads;

namespace BlobDock.Tests;

public sealed class UploadPartTests(BlobDockApp app)
{
    private readonly HttpClient _client = app.CreateApiClient();

    [Fact]
    public async Task Every_part_can_be_uploaded_and_is_listed_as_received()
    {
        var (created, bytes) = await _client.UploadAllPartsAsync(12 * MiB);

        var upload = await _client.GetUploadAsync(created.UploadId);

        Assert.Equal([1, 2, 3], upload.ReceivedParts.Select(p => p.PartNumber));
        Assert.Equal([5 * MiB, 5 * MiB, 2 * MiB], upload.ReceivedParts.Select(p => p.Size));
        Assert.Equal(Sha256Of(bytes.AsSpan(10 * MiB)), upload.ReceivedParts[2].Sha256);
        Assert.Empty(upload.MissingParts);
    }

    [Fact]
    public async Task A_part_is_answered_with_its_size_hash_and_etag()
    {
        var created = await _client.StartAsync(1000);
        var bytes = RandomBytes(1000);

        var response = await _client.PutPartAsync(created.UploadId, 1, bytes);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var part = await response.Content.ReadFromJsonAsync<PartUploadedResponse>(TestContext.Current.CancellationToken);
        Assert.Equal(1000, part!.Size);
        Assert.Equal(Sha256Of(bytes), part.Sha256);
        Assert.False(string.IsNullOrEmpty(part.ETag));
    }

    [Fact]
    public async Task The_part_ends_up_in_the_storage_multipart_upload()
    {
        var created = await _client.StartAsync(7 * MiB);
        await _client.PutPartAsync(created.UploadId, 2, RandomBytes(2 * MiB));

        await using var db = app.CreateDbContext();
        var upload = await db.Uploads.SingleAsync(u => u.Id == created.UploadId, TestContext.Current.CancellationToken);
        var parts = await app.S3.ListPartsAsync(new ListPartsRequest
        {
            BucketName = BlobDockApp.Bucket,
            Key = upload.ObjectKey,
            UploadId = upload.S3UploadId
        }, TestContext.Current.CancellationToken);

        var part = Assert.Single(parts.Parts);
        Assert.Equal(2, part.PartNumber);
        Assert.Equal(2 * MiB, part.Size);
    }

    [Fact]
    public async Task Sending_the_same_part_again_replaces_it()
    {
        var created = await _client.StartAsync(1000);
        await _client.PutPartAsync(created.UploadId, 1, RandomBytes(1000));
        var second = RandomBytes(1000);

        var response = await _client.PutPartAsync(created.UploadId, 1, second);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var upload = await _client.GetUploadAsync(created.UploadId);
        var part = Assert.Single(upload.ReceivedParts);
        Assert.Equal(Sha256Of(second), part.Sha256);
    }

    [Fact]
    public async Task A_wrong_checksum_gets_422_and_the_part_is_not_recorded()
    {
        var created = await _client.StartAsync(1000);

        var response = await _client.PutPartAsync(created.UploadId, 1, RandomBytes(1000), sha256: new string('0', 64));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var upload = await _client.GetUploadAsync(created.UploadId);
        Assert.Empty(upload.ReceivedParts);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    public async Task A_part_number_outside_the_upload_gets_400(int partNumber)
    {
        var created = await _client.StartAsync(12 * MiB);

        var response = await _client.PutPartAsync(created.UploadId, partNumber, RandomBytes(10));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task A_missing_checksum_header_gets_400()
    {
        var created = await _client.StartAsync(1000);
        var request = new HttpRequestMessage(HttpMethod.Put, $"/api/uploads/{created.UploadId}/parts/1")
        {
            Content = new ByteArrayContent(RandomBytes(1000))
        };
        request.Content.Headers.ContentType = new("application/octet-stream");

        var response = await _client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task A_part_that_is_not_sent_as_octet_stream_gets_415()
    {
        var created = await _client.StartAsync(1000);
        var bytes = RandomBytes(1000);
        var request = new HttpRequestMessage(HttpMethod.Put, $"/api/uploads/{created.UploadId}/parts/1")
        {
            Content = new FormUrlEncodedContent([new("a", "b")])
        };
        request.Headers.Add("X-Content-SHA256", Sha256Of(bytes));

        var response = await _client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
    }

    [Fact]
    public async Task More_bytes_than_the_part_size_get_413()
    {
        var created = await _client.StartAsync(1000);

        var response = await _client.PutPartAsync(created.UploadId, 1, RandomBytes(1001));

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
    }

    [Fact]
    public async Task Fewer_bytes_than_the_part_size_get_400()
    {
        var created = await _client.StartAsync(12 * MiB);

        var response = await _client.PutPartAsync(created.UploadId, 1, RandomBytes(MiB));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task A_part_for_an_unknown_upload_gets_404()
    {
        var response = await _client.PutPartAsync(Guid.NewGuid(), 1, RandomBytes(10));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task A_part_after_the_upload_expired_gets_409()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var factory = app.CreateFactory(builder =>
            builder.ConfigureTestServices(services => services.AddSingleton<TimeProvider>(clock)));
        var client = BlobDockApp.WithApiKey(factory.CreateClient());
        var created = await client.StartAsync(1000);

        clock.Advance(TimeSpan.FromHours(24));
        var response = await client.PutPartAsync(created.UploadId, 1, RandomBytes(1000));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }
}
