using BlobDock.Core;
using BlobDock.Core.Maintenance;
using BlobDock.Core.Thumbnails;
using BlobDock.Worker.Maintenance;
using BlobDock.Worker.Thumbnails;
using Hangfire;

namespace BlobDock.Worker;

public static class WorkerServices
{
    public static IServiceCollection AddBlobDockWorker(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddBlobDockCore(configuration);
        services.AddBlobDockJobs(configuration);
        services.Configure<ThumbnailOptions>(configuration.GetSection(ThumbnailOptions.Section));
        services.AddScoped<IThumbnailJob, ThumbnailJob>();
        services.AddScoped<IMaintenanceJobs, MaintenanceJobs>();
        services.AddHostedService<RecurringJobsRegistration>();

        services.AddHangfireServer(options =>
        {
            options.ServerName = $"blobdock-worker-{Environment.MachineName}";
            options.WorkerCount = configuration.GetValue("Worker:Concurrency", 4);
            options.SchedulePollingInterval = TimeSpan.FromSeconds(5);
        });

        return services;
    }
}
