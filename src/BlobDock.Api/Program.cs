using System.Text.Json;
using System.Text.Json.Serialization;
using BlobDock.Api;
using BlobDock.Api.Health;
using BlobDock.Api.Links;
using BlobDock.Api.Security;
using BlobDock.Core;
using BlobDock.Core.Storage;
using Hangfire;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddBlobDockCore(builder.Configuration);
builder.Services.AddSingleton<BucketInitializer>();
builder.Services.AddBlobDockJobs(builder.Configuration);

builder.Services.AddOptions<ApiKeyOptions>()
    .Bind(builder.Configuration.GetSection(ApiKeyOptions.Section))
    .ValidateDataAnnotations()
    .ValidateOnStart();

builder.Services.AddOptions<SigningOptions>()
    .Bind(builder.Configuration.GetSection(SigningOptions.Section))
    .ValidateOnStart();
builder.Services.AddSingleton<IValidateOptions<SigningOptions>, SigningOptionsValidator>();
builder.Services.AddSingleton<LinkSigner>();

builder.Services.AddProblemDetails();
builder.Services.AddControllers()
    .AddJsonOptions(options =>
        options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseUpper)));

builder.Services.AddHealthChecks()
    .AddCheck<PostgresHealthCheck>("postgres")
    .AddCheck<ObjectStorageHealthCheck>("storage");

var app = builder.Build();

await app.InitializeAsync();

app.UseExceptionHandler();
app.UseStatusCodePages();

if (app.Environment.IsDevelopment())
{
    app.UseHangfireDashboard("/hangfire", new DashboardOptions { Authorization = [] });
}

app.MapControllers();
app.MapHealthChecks("/health", new HealthCheckOptions { ResponseWriter = WriteHealthAsync });

app.Run();

static Task WriteHealthAsync(HttpContext context, HealthReport report)
{
    context.Response.ContentType = "application/json";
    var body = new
    {
        status = report.Status.ToString(),
        checks = report.Entries.ToDictionary(entry => entry.Key, entry => entry.Value.Status.ToString())
    };
    return context.Response.WriteAsync(JsonSerializer.Serialize(body, JsonSerializerOptions.Web));
}

public partial class Program;
