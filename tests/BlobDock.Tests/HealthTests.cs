using System.Net;
using System.Net.Http.Json;

namespace BlobDock.Tests;

public sealed class HealthTests(BlobDockApp app)
{
    [Fact]
    public async Task Health_reports_postgres_and_storage_as_healthy()
    {
        var response = await app.CreateClient().GetAsync("/health", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<HealthBody>(TestContext.Current.CancellationToken);
        Assert.Equal("Healthy", body!.Status);
        Assert.Equal("Healthy", body.Checks["postgres"]);
        Assert.Equal("Healthy", body.Checks["storage"]);
    }

    private sealed record HealthBody(string Status, Dictionary<string, string> Checks);
}
