using Amazon.S3;
using BlobDock.Core.Data;
using BlobDock.Core.Thumbnails;
using Hangfire;
using Microsoft.AspNetCore.TestHost;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Testcontainers.PostgreSql;

[assembly: AssemblyFixture(typeof(BlobDock.Tests.BlobDockApp))]

namespace BlobDock.Tests;

public sealed class BlobDockApp : IAsyncLifetime
{
    public const string Bucket = "blobdock";
    public const string ApiKey = "test-api-key-0123456789";
    public const string SigningKey = "test-signing-key-k1-0123456789abcdef";

    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:18")
        .WithDatabase("blobdock")
        .WithUsername("blobdock")
        .WithPassword("blobdock")
        .Build();

    private readonly IContainer _storage = new ContainerBuilder("rustfs/rustfs:1.0.7")
        .WithEnvironment("RUSTFS_ACCESS_KEY", "blobdock")
        .WithEnvironment("RUSTFS_SECRET_KEY", "blobdock-secret")
        .WithPortBinding(9000, true)
        .WithWaitStrategy(Wait.ForUnixContainer()
            .UntilHttpRequestIsSucceeded(request => request.ForPort(9000).ForPath("/health")))
        .Build();

    private WebApplicationFactory<Program>? _factory;

    public WebApplicationFactory<Program> Factory =>
        _factory ?? throw new InvalidOperationException("The app is not started.");

    public string ConnectionString => _postgres.GetConnectionString();

    public string StorageUrl => $"http://{_storage.Hostname}:{_storage.GetMappedPublicPort(9000)}";

    public HttpClient CreateClient() => Factory.CreateClient();

    public HttpClient CreateApiClient() => WithApiKey(Factory.CreateClient());

    public static HttpClient WithApiKey(HttpClient client)
    {
        client.DefaultRequestHeaders.Add("X-Api-Key", ApiKey);
        return client;
    }

    public WebApplicationFactory<Program> CreateFactory(Action<IWebHostBuilder> configure) =>
        Factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureTestServices(services =>
                services.AddSingleton<IThumbnailScheduler>(new RecordingThumbnailScheduler()));
            configure(builder);
        });

    public Dictionary<string, string?> Settings => new()
    {
        ["ConnectionStrings:Postgres"] = ConnectionString,
        ["Storage:ServiceUrl"] = StorageUrl,
        ["Storage:AccessKey"] = "blobdock",
        ["Storage:SecretKey"] = "blobdock-secret",
        ["Storage:Bucket"] = Bucket
    };

    public IAmazonS3 S3 => Factory.Services.GetRequiredService<IAmazonS3>();

    public BlobDockDbContext CreateDbContext() =>
        Factory.Services.CreateScope().ServiceProvider.GetRequiredService<BlobDockDbContext>();

    public async ValueTask InitializeAsync()
    {
        await Task.WhenAll(_postgres.StartAsync(), _storage.StartAsync());

        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.UseSetting("ConnectionStrings:Postgres", ConnectionString);
            builder.UseSetting("Storage:ServiceUrl", StorageUrl);
            builder.UseSetting("Storage:AccessKey", "blobdock");
            builder.UseSetting("Storage:SecretKey", "blobdock-secret");
            builder.UseSetting("Storage:Bucket", Bucket);
            builder.UseSetting("ApiKey:Key", ApiKey);
            builder.UseSetting("Signing:ActiveKeyId", "k1");
            builder.UseSetting("Signing:Keys:k1", SigningKey);
        });

        _ = _factory.Server;
        _ = _factory.Services.GetRequiredService<JobStorage>();
    }

    public async ValueTask DisposeAsync()
    {
        if (_factory is not null)
        {
            await _factory.DisposeAsync();
        }

        await Task.WhenAll(_postgres.DisposeAsync().AsTask(), _storage.DisposeAsync().AsTask());
    }
}
