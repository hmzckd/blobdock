using System.Net.Http.Json;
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
}
