using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Options;

namespace BlobDock.Tests;

public sealed class ApiKeyTests(BlobDockApp app)
{
    [Fact]
    public async Task A_request_without_a_key_gets_401_problem_details()
    {
        var response = await app.CreateClient().GetAsync("/api/info", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task A_request_with_a_wrong_key_gets_401()
    {
        var client = app.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", "wrong-key-0123456789");

        var response = await client.GetAsync("/api/info", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Health_does_not_need_a_key()
    {
        var response = await app.CreateClient().GetAsync("/health", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public void The_app_refuses_to_start_without_a_key()
    {
        using var factory = app.CreateFactory(builder => builder.UseSetting("ApiKey:Key", ""));

        Assert.Throws<OptionsValidationException>(() => factory.Server);
    }
}
