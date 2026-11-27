using System.Net.Http.Json;
using BlobDock.Api.Contracts;
using BlobDock.Core.Data;
using BlobDock.Core.Maintenance;
using BlobDock.Worker;
using Hangfire;
using Hangfire.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using static BlobDock.Tests.Uploads;

namespace BlobDock.Tests;

[CollectionDefinition(nameof(WorkerHostTests), DisableParallelization = true)]
public sealed class WorkerHostCollection;

[Collection(nameof(WorkerHostTests))]
public sealed class WorkerHostTests(BlobDockApp app)
{
    private readonly HttpClient _client = app.CreateApiClient();

    [Fact]
    public async Task The_worker_picks_up_the_job_that_the_api_queued()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration.AddInMemoryCollection(app.Settings);
        builder.Services.AddBlobDockWorker(builder.Configuration);
        using var worker = builder.Build();
        await worker.StartAsync(TestContext.Current.CancellationToken);

        try
        {
            var image = TestImages.Create(640, 480);
            var (file, _) = await _client.UploadFileAsync(image.Length, fileName: "photo.png", contentType: "image/png", bytes: image);
            var fileId = file.FileId;

            var status = ThumbnailStatus.Pending;
            var deadline = DateTime.UtcNow.AddSeconds(30);
            while (status == ThumbnailStatus.Pending && DateTime.UtcNow < deadline)
            {
                await Task.Delay(200, TestContext.Current.CancellationToken);
                var current = await _client.GetFromJsonAsync<FileResponse>($"/api/files/{fileId}", Json, TestContext.Current.CancellationToken);
                status = current!.ThumbnailStatus;
            }

            Assert.Equal(ThumbnailStatus.Ready, status);

            using var connection = worker.Services.GetRequiredService<JobStorage>().GetConnection();
            Assert.Equivalent(
                new[] { IMaintenanceJobs.ExpireUploads, IMaintenanceJobs.PurgeDeletedFiles, IMaintenanceJobs.RequeueThumbnails },
                connection.GetRecurringJobs().Select(job => job.Id));
        }
        finally
        {
            await worker.StopAsync(TestContext.Current.CancellationToken);
        }
    }
}
