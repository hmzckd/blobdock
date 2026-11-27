using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using BlobDock.Api.Contracts;

namespace BlobDock.Tests;

public static class Uploads
{
    public const int MiB = 1024 * 1024;

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseUpper) }
    };

    public static async Task<CreateUploadResponse> StartAsync(
        this HttpClient client,
        long size,
        int partSize = 5 * MiB,
        string fileName = "report.pdf",
        string? contentType = "application/pdf")
    {
        var response = await client.PostAsJsonAsync(
            "/api/uploads",
            new CreateUploadRequest(fileName, size, partSize, contentType),
            TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<CreateUploadResponse>(Json, TestContext.Current.CancellationToken))!;
    }

    public static async Task<UploadResponse> GetUploadAsync(this HttpClient client, Guid uploadId) =>
        (await client.GetFromJsonAsync<UploadResponse>($"/api/uploads/{uploadId}", Json, TestContext.Current.CancellationToken))!;

    public static byte[] RandomBytes(long size)
    {
        var bytes = new byte[size];
        Random.Shared.NextBytes(bytes);
        return bytes;
    }

    public static string Sha256Of(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    public static Task<HttpResponseMessage> PutPartAsync(
        this HttpClient client,
        Guid uploadId,
        int partNumber,
        ReadOnlyMemory<byte> bytes,
        string? sha256 = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Put, $"/api/uploads/{uploadId}/parts/{partNumber}")
        {
            Content = new ReadOnlyMemoryContent(bytes)
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        request.Headers.Add("X-Content-SHA256", sha256 ?? Sha256Of(bytes.Span));
        return client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    public static async Task<(CreateUploadResponse Upload, byte[] Bytes)> UploadAllPartsAsync(
        this HttpClient client,
        long size,
        int partSize = 5 * MiB,
        string fileName = "report.pdf",
        string? contentType = "application/pdf",
        byte[]? bytes = null)
    {
        bytes ??= RandomBytes(size);
        var upload = await client.StartAsync(size, partSize, fileName, contentType);
        for (var part = 1; part <= upload.PartCount; part++)
        {
            var offset = (part - 1) * partSize;
            var length = (int)Math.Min(partSize, size - offset);
            var response = await client.PutPartAsync(upload.UploadId, part, bytes.AsMemory(offset, length));
            response.EnsureSuccessStatusCode();
        }

        return (upload, bytes);
    }

    public static Task<HttpResponseMessage> CompleteAsync(this HttpClient client, Guid uploadId, string sha256) =>
        client.PostAsJsonAsync(
            $"/api/uploads/{uploadId}/complete",
            new CompleteUploadRequest(sha256),
            TestContext.Current.CancellationToken);

    public static async Task<(CompleteUploadResponse File, byte[] Bytes)> UploadFileAsync(
        this HttpClient client,
        long size,
        int partSize = 5 * MiB,
        string fileName = "report.pdf",
        string? contentType = "application/pdf",
        byte[]? bytes = null)
    {
        var (upload, content) = await client.UploadAllPartsAsync(size, partSize, fileName, contentType, bytes);
        var response = await client.CompleteAsync(upload.UploadId, Sha256Of(content));
        response.EnsureSuccessStatusCode();
        var file = await response.Content.ReadFromJsonAsync<CompleteUploadResponse>(Json, TestContext.Current.CancellationToken);
        return (file!, content);
    }
}
