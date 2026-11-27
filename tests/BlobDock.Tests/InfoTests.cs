using System.Net.Http.Json;
using BlobDock.Api.Controllers;

namespace BlobDock.Tests;

public sealed class InfoTests(BlobDockApp app)
{
    [Fact]
    public async Task Info_returns_the_service_name()
    {
        var info = await app.CreateApiClient()
            .GetFromJsonAsync<InfoResponse>("/api/info", TestContext.Current.CancellationToken);

        Assert.Equal("BlobDock", info!.Service);
    }
}
