using BlobDock.Core.Data;
using BlobDock.Core.Storage;
using Microsoft.EntityFrameworkCore;

namespace BlobDock.Api;

public static class Startup
{
    public static async Task InitializeAsync(this WebApplication app)
    {
        await using var scope = app.Services.CreateAsyncScope();

        if (app.Configuration.GetValue("Database:MigrateOnStartup", true))
        {
            var db = scope.ServiceProvider.GetRequiredService<BlobDockDbContext>();
            await db.Database.MigrateAsync();
        }

        await scope.ServiceProvider.GetRequiredService<BucketInitializer>().EnsureBucketAsync();
    }
}
