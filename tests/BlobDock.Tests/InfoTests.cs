using System.Net.Http.Json;
using BlobDock.Api.Controllers;
using Microsoft.AspNetCore.Mvc.Testing;

namespace BlobDock.Tests;

public sealed class InfoTests(WebApplicationFactory<Program> factory) : IClassFixture<WebApplicationFactory<Program>>
{
    [Fact]
    public async Task Info_returns_the_service_name()
    {
        var info = await factory.CreateClient()
            .GetFromJsonAsync<InfoResponse>("/api/info", TestContext.Current.CancellationToken);

        Assert.Equal("BlobDock", info!.Service);
    }
}
