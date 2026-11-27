namespace BlobDock.Worker;

public static class Program
{
    public static void Main(string[] args)
    {
        var builder = Host.CreateApplicationBuilder(args);

        builder.Services.AddBlobDockWorker(builder.Configuration);

        builder.Build().Run();
    }
}
