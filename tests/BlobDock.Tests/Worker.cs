using BlobDock.Core;
using BlobDock.Core.Thumbnails;
using BlobDock.Worker.Maintenance;
using BlobDock.Worker.Thumbnails;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace BlobDock.Tests;

public static class Worker
{
    public static Task RunThumbnailJobAsync(this BlobDockApp app, Guid fileId, Action<ThumbnailOptions>? configure = null) =>
        app.RunAsync<ThumbnailJob>(
            job => job.GenerateAsync(fileId, TestContext.Current.CancellationToken),
            services => services.Configure<ThumbnailOptions>(options => configure?.Invoke(options)));

    public static async Task<int> RunMaintenanceAsync(
        this BlobDockApp app,
        Func<MaintenanceJobs, Task<int>> job,
        TimeProvider? clock = null,
        IThumbnailScheduler? scheduler = null)
    {
        var result = 0;
        await app.RunAsync<MaintenanceJobs>(async jobs => result = await job(jobs), services =>
        {
            if (clock is not null)
            {
                services.AddSingleton(clock);
            }

            services.AddSingleton(scheduler ?? new RecordingThumbnailScheduler());
        });
        return result;
    }

    private static async Task RunAsync<TJob>(this BlobDockApp app, Func<TJob, Task> run, Action<IServiceCollection> configure)
        where TJob : class
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(app.Settings).Build();
        var services = new ServiceCollection()
            .AddLogging()
            .AddBlobDockCore(configuration)
            .AddScoped<TJob>();
        configure(services);

        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        await run(scope.ServiceProvider.GetRequiredService<TJob>());
    }
}
