using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace BlobDock.Cli;

public sealed record StartedUpload(Guid UploadId, int PartSize, int PartCount, DateTimeOffset ExpiresAt);

public sealed record UploadState(Guid UploadId, string Status, int PartCount, Guid? FileId, int[] MissingParts);

public sealed record CompletedFile(Guid FileId, long Size, string Sha256);

public sealed record Link(string Url, DateTimeOffset ExpiresAt);

public sealed class BlobDockException(HttpStatusCode status, string message) : Exception(message)
{
    public HttpStatusCode Status { get; } = status;
}

public sealed class BlobDockClient(HttpClient http, Retry retry)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public Task<StartedUpload> StartUploadAsync(string fileName, long size, int partSize, string contentType, CancellationToken ct) =>
        SendAsync<StartedUpload>(() => new HttpRequestMessage(HttpMethod.Post, "api/uploads")
        {
            Content = JsonContent.Create(new { fileName, size, partSize, contentType })
        }, ct);

    public Task<UploadState> GetUploadAsync(Guid uploadId, CancellationToken ct) =>
        SendAsync<UploadState>(() => new HttpRequestMessage(HttpMethod.Get, $"api/uploads/{uploadId}"), ct);

    public Task PutPartAsync(Guid uploadId, int partNumber, ReadOnlyMemory<byte> bytes, string sha256, CancellationToken ct) =>
        SendAsync<JsonElement>(() =>
        {
            var request = new HttpRequestMessage(HttpMethod.Put, $"api/uploads/{uploadId}/parts/{partNumber}")
            {
                Content = new ReadOnlyMemoryContent(bytes)
            };
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            request.Headers.Add("X-Content-SHA256", sha256);
            return request;
        }, ct, retryUnprocessable: true);

    public Task<CompletedFile> CompleteAsync(Guid uploadId, string sha256, CancellationToken ct) =>
        SendAsync<CompletedFile>(() => new HttpRequestMessage(HttpMethod.Post, $"api/uploads/{uploadId}/complete")
        {
            Content = JsonContent.Create(new { sha256 })
        }, ct);

    public Task<Link> CreateLinkAsync(Guid fileId, int expiresInSeconds, string variant, CancellationToken ct) =>
        SendAsync<Link>(() => new HttpRequestMessage(HttpMethod.Post, $"api/files/{fileId}/links")
        {
            Content = JsonContent.Create(new { expiresInSeconds, variant })
        }, ct);

    private async Task<T> SendAsync<T>(Func<HttpRequestMessage> create, CancellationToken ct, bool retryUnprocessable = false)
    {
        using var response = await retry.SendAsync(http, create, ct, retryUnprocessable);
        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync(ct);
            throw new BlobDockException(response.StatusCode, $"{(int)response.StatusCode} {response.ReasonPhrase}: {body}");
        }

        return (await response.Content.ReadFromJsonAsync<T>(Json, ct))!;
    }
}
