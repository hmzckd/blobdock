using BlobDock.Core.Maintenance;
using Hangfire;

namespace BlobDock.Worker.Maintenance;

public sealed class RecurringJobsRegistration(IRecurringJobManager recurringJobs) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        recurringJobs.AddOrUpdate<IMaintenanceJobs>(
            IMaintenanceJobs.ExpireUploads, jobs => jobs.ExpireUploadsAsync(CancellationToken.None), Cron.Hourly());
        recurringJobs.AddOrUpdate<IMaintenanceJobs>(
            IMaintenanceJobs.PurgeDeletedFiles, jobs => jobs.PurgeDeletedFilesAsync(CancellationToken.None), "*/10 * * * *");
        recurringJobs.AddOrUpdate<IMaintenanceJobs>(
            IMaintenanceJobs.RequeueThumbnails, jobs => jobs.RequeueThumbnailsAsync(CancellationToken.None), "*/10 * * * *");
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
