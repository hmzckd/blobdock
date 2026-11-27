using BlobDock.Core;
using BlobDock.Worker.Thumbnails;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace BlobDock.Tests;

public static class Worker
{
    public static async Task RunThumbnailJobAsync(this BlobDockApp app, Guid fileId, Action<ThumbnailOptions>? configure = null)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(app.Settings).Build();
        var services = new ServiceCollection()
            .AddLogging()
            .AddBlobDockCore(configuration)
            .Configure<ThumbnailOptions>(options => configure?.Invoke(options))
            .AddScoped<ThumbnailJob>();

        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ThumbnailJob>().GenerateAsync(fileId, TestContext.Current.CancellationToken);
    }
}
