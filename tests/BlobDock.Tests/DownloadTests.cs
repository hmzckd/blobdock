using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using BlobDock.Api.Contracts;
using BlobDock.Core.Data;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using static BlobDock.Tests.Uploads;

namespace BlobDock.Tests;

public sealed class DownloadTests(BlobDockApp app)
{
    private readonly HttpClient _api = app.CreateApiClient();
    private readonly HttpClient _anonymous = app.CreateClient();

    private async Task<string> LinkAsync(HttpClient api, Guid fileId, int seconds = 900)
    {
        var response = await api.PostAsJsonAsync($"/api/files/{fileId}/links", new CreateLinkRequest(seconds, null),
            TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        var link = await response.Content.ReadFromJsonAsync<LinkResponse>(TestContext.Current.CancellationToken);
        return new Uri(link!.Url).PathAndQuery;
    }

    private Task<HttpResponseMessage> GetAsync(string path, Action<HttpRequestHeaders>? headers = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        headers?.Invoke(request.Headers);
        return _anonymous.SendAsync(request, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task A_valid_link_downloads_the_whole_file_without_an_api_key()
    {
        var (file, bytes) = await _api.UploadFileAsync(1000, fileName: "report.pdf", contentType: "application/pdf");
        var path = await LinkAsync(_api, file.FileId);

        var response = await GetAsync(path);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(bytes, await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
        Assert.Equal("application/pdf", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(1000, response.Content.Headers.ContentLength);
        Assert.Equal($"\"{Sha256Of(bytes)}\"", response.Headers.ETag?.Tag);
        Assert.Equal("bytes", Assert.Single(response.Headers.AcceptRanges));
        Assert.Equal("attachment", response.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Equal("report.pdf", response.Content.Headers.ContentDisposition?.FileName?.Trim('"'));
        Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));
    }

    [Fact]
    public async Task A_range_returns_206_with_only_those_bytes()
    {
        var (file, bytes) = await _api.UploadFileAsync(1000);
        var path = await LinkAsync(_api, file.FileId);

        var response = await GetAsync(path, h => h.Range = new RangeHeaderValue(10, 19));

        Assert.Equal(HttpStatusCode.PartialContent, response.StatusCode);
        Assert.Equal("bytes 10-19/1000", response.Content.Headers.ContentRange?.ToString());
        Assert.Equal(bytes[10..20], await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_range_across_a_part_boundary_is_read_correctly()
    {
        var (file, bytes) = await _api.UploadFileAsync(12 * MiB);
        var path = await LinkAsync(_api, file.FileId);

        var response = await GetAsync(path, h => h.Range = new RangeHeaderValue(5 * MiB - 3, 5 * MiB + 2));

        Assert.Equal(bytes[(5 * MiB - 3)..(5 * MiB + 3)], await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_broken_download_can_continue_where_it_stopped()
    {
        var (file, bytes) = await _api.UploadFileAsync(1000);
        var path = await LinkAsync(_api, file.FileId);

        var first = await GetAsync(path, h => h.Range = new RangeHeaderValue(0, 599));
        var etag = first.Headers.ETag!;
        var rest = await GetAsync(path, h =>
        {
            h.Range = new RangeHeaderValue(600, null);
            h.IfRange = new RangeConditionHeaderValue(etag);
        });

        Assert.Equal(HttpStatusCode.PartialContent, rest.StatusCode);
        var joined = (await first.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken))
            .Concat(await rest.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken)).ToArray();
        Assert.Equal(Sha256Of(bytes), Sha256Of(joined));
    }

    [Fact]
    public async Task An_if_range_that_does_not_match_sends_the_whole_file()
    {
        var (file, _) = await _api.UploadFileAsync(1000);
        var path = await LinkAsync(_api, file.FileId);

        var response = await GetAsync(path, h =>
        {
            h.Range = new RangeHeaderValue(600, null);
            h.IfRange = new RangeConditionHeaderValue(new EntityTagHeaderValue("\"something-else\""));
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1000, response.Content.Headers.ContentLength);
    }

    [Fact]
    public async Task A_range_past_the_end_gets_416()
    {
        var (file, _) = await _api.UploadFileAsync(1000);
        var path = await LinkAsync(_api, file.FileId);

        var response = await GetAsync(path, h => h.Range = new RangeHeaderValue(1000, null));

        Assert.Equal(HttpStatusCode.RequestedRangeNotSatisfiable, response.StatusCode);
        Assert.Equal("bytes */1000", response.Content.Headers.ContentRange?.ToString());
    }

    [Fact]
    public async Task Head_returns_the_headers_without_a_body()
    {
        var (file, _) = await _api.UploadFileAsync(1000);
        var path = await LinkAsync(_api, file.FileId);

        var response = await _anonymous.SendAsync(new HttpRequestMessage(HttpMethod.Head, path), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1000, response.Content.Headers.ContentLength);
        Assert.Empty(await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_non_ascii_file_name_is_sent_as_utf8()
    {
        var (file, _) = await _api.UploadFileAsync(1000, fileName: "rapor-ğüş.pdf");
        var path = await LinkAsync(_api, file.FileId);

        var response = await GetAsync(path);

        Assert.Equal("rapor-ğüş.pdf", response.Content.Headers.ContentDisposition?.FileNameStar);
    }

    [Fact]
    public async Task A_changed_link_gets_403()
    {
        var (file, _) = await _api.UploadFileAsync(1000);
        var path = await LinkAsync(_api, file.FileId);
        var exp = path.Split('&').Single(p => p.StartsWith("exp="))[4..];

        var response = await GetAsync(path.Replace($"exp={exp}", $"exp={long.Parse(exp) + 86400}"));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task A_link_without_a_signature_gets_403()
    {
        var (file, _) = await _api.UploadFileAsync(1000);

        var response = await GetAsync($"/d/{file.FileId}");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task An_expired_link_gets_403()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var factory = app.CreateFactory(builder =>
            builder.ConfigureTestServices(services => services.AddSingleton<TimeProvider>(clock)));
        var api = BlobDockApp.WithApiKey(factory.CreateClient());
        var (file, _) = await api.UploadFileAsync(1000);
        var path = await LinkAsync(api, file.FileId, seconds: 60);

        clock.Advance(TimeSpan.FromSeconds(61));
        var response = await factory.CreateClient().GetAsync(path, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task A_link_to_a_deleted_file_gets_404()
    {
        var (file, _) = await _api.UploadFileAsync(1000);
        var path = await LinkAsync(_api, file.FileId);
        await using (var db = app.CreateDbContext())
        {
            await db.Files.Where(f => f.Id == file.FileId)
                .ExecuteUpdateAsync(set => set.SetProperty(f => f.DeletedAt, DateTimeOffset.UtcNow), TestContext.Current.CancellationToken);
        }

        var response = await GetAsync(path);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
