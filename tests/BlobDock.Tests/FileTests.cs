using System.Net;
using System.Net.Http.Json;
using BlobDock.Api.Contracts;
using BlobDock.Core.Data;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using static BlobDock.Tests.Uploads;

namespace BlobDock.Tests;

public sealed class FileTests(BlobDockApp app)
{
    private readonly HttpClient _client = app.CreateApiClient();

    private Task<HttpResponseMessage> CreateLinkAsync(Guid fileId, int? expiresInSeconds = null, string? variant = null) =>
        _client.PostAsJsonAsync($"/api/files/{fileId}/links", new CreateLinkRequest(expiresInSeconds, variant),
            TestContext.Current.CancellationToken);

    [Fact]
    public async Task A_stored_file_can_be_read()
    {
        var (created, bytes) = await _client.UploadFileAsync(1000, fileName: "notes.txt", contentType: "text/plain");

        var file = await _client.GetFromJsonAsync<FileResponse>($"/api/files/{created.FileId}", Json, TestContext.Current.CancellationToken);

        Assert.Equal("notes.txt", file!.FileName);
        Assert.Equal(1000, file.Size);
        Assert.Equal(Sha256Of(bytes), file.Sha256);
        Assert.Equal(ThumbnailStatus.Pending, file.ThumbnailStatus);
    }

    [Fact]
    public async Task An_unknown_file_gets_404()
    {
        var response = await _client.GetAsync($"/api/files/{Guid.NewGuid()}", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task A_deleted_file_gets_404_and_no_link()
    {
        var (created, _) = await _client.UploadFileAsync(1000);
        await using (var db = app.CreateDbContext())
        {
            await db.Files.Where(f => f.Id == created.FileId)
                .ExecuteUpdateAsync(set => set.SetProperty(f => f.DeletedAt, DateTimeOffset.UtcNow), TestContext.Current.CancellationToken);
        }

        var get = await _client.GetAsync($"/api/files/{created.FileId}", TestContext.Current.CancellationToken);
        var link = await CreateLinkAsync(created.FileId);

        Assert.Equal(HttpStatusCode.NotFound, get.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, link.StatusCode);
    }

    [Fact]
    public async Task A_link_points_to_the_download_path_and_expires_in_15_minutes_by_default()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 11, 27, 12, 0, 0, TimeSpan.Zero));
        await using var factory = app.CreateFactory(builder =>
            builder.ConfigureTestServices(services => services.AddSingleton<TimeProvider>(clock)));
        var client = BlobDockApp.WithApiKey(factory.CreateClient());
        var (created, _) = await client.UploadFileAsync(1000);

        var response = await client.PostAsJsonAsync($"/api/files/{created.FileId}/links", new CreateLinkRequest(null, null),
            TestContext.Current.CancellationToken);

        var link = await response.Content.ReadFromJsonAsync<LinkResponse>(TestContext.Current.CancellationToken);
        var url = new Uri(link!.Url);
        Assert.Equal($"/d/{created.FileId}", url.AbsolutePath);
        Assert.StartsWith($"?v=original&exp={clock.GetUtcNow().AddMinutes(15).ToUnixTimeSeconds()}&kid=k1&sig=", url.Query);
        Assert.Equal(clock.GetUtcNow().AddMinutes(15), link.ExpiresAt);
    }

    [Theory]
    [InlineData(0, null)]
    [InlineData(86401, null)]
    [InlineData(60, "big")]
    public async Task Invalid_link_requests_get_400(int seconds, string? variant)
    {
        var (created, _) = await _client.UploadFileAsync(1000);

        var response = await CreateLinkAsync(created.FileId, seconds, variant);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task A_link_may_last_24_hours()
    {
        var (created, _) = await _client.UploadFileAsync(1000);

        var response = await CreateLinkAsync(created.FileId, 86400);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task A_thumbnail_link_before_the_thumbnail_is_ready_gets_409()
    {
        var (created, _) = await _client.UploadFileAsync(1000);

        var response = await CreateLinkAsync(created.FileId, variant: "thumbnail");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public void The_app_refuses_to_start_without_a_valid_signing_key()
    {
        using var factory = app.CreateFactory(builder => builder.UseSetting("Signing:ActiveKeyId", "missing"));

        Assert.Throws<OptionsValidationException>(() => factory.Server);
    }
}
