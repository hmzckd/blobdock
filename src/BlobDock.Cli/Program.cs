namespace BlobDock.Cli;

public static class Program
{
    private const string Usage = """
        Usage:
          blobdock upload <file> [--part-size-mb 8] [--parallel 4]
          blobdock link <fileId> [--minutes 15] [--thumbnail]
          blobdock download <url> <target>

        Environment:
          BLOBDOCK_URL      default http://localhost:5090
          BLOBDOCK_API_KEY  default dev-api-key-0123456789
        """;

    public static async Task<int> Main(string[] args)
    {
        if (args.Length < 2)
        {
            Console.Error.WriteLine(Usage);
            return 2;
        }

        using var cancel = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cancel.Cancel();
        };

        var baseUrl = Environment.GetEnvironmentVariable("BLOBDOCK_URL") ?? "http://localhost:5090";
        var apiKey = Environment.GetEnvironmentVariable("BLOBDOCK_API_KEY") ?? "dev-api-key-0123456789";
        using var http = new HttpClient { BaseAddress = new Uri(baseUrl.TrimEnd('/') + "/"), Timeout = TimeSpan.FromMinutes(10) };
        http.DefaultRequestHeaders.Add("X-Api-Key", apiKey);
        var retry = new Retry();
        var client = new BlobDockClient(http, retry);

        try
        {
            switch (args[0])
            {
                case "upload" when !File.Exists(args[1]):
                    Console.Error.WriteLine($"File not found: {args[1]}");
                    return 2;

                case "upload":
                    var partSize = Option(args, "--part-size-mb", 8) * 1024 * 1024;
                    var parallel = Option(args, "--parallel", 4);
                    var file = await new Uploader(client, Console.WriteLine).UploadAsync(args[1], partSize, parallel, cancel.Token);
                    Console.WriteLine(file.FileId);
                    return 0;

                case "link" when !Guid.TryParse(args[1], out _):
                    Console.Error.WriteLine($"Not a file id: {args[1]}");
                    return 2;

                case "link":
                    var minutes = Option(args, "--minutes", 15);
                    var variant = args.Contains("--thumbnail") ? "thumbnail" : "original";
                    var link = await client.CreateLinkAsync(Guid.Parse(args[1]), minutes * 60, variant, cancel.Token);
                    Console.WriteLine(link.Url);
                    return 0;

                case "download" when args.Length >= 3:
                    using (var anonymous = new HttpClient { Timeout = TimeSpan.FromMinutes(30) })
                    {
                        await new Downloader(anonymous, retry, Console.WriteLine).DownloadAsync(args[1], args[2], cancel.Token);
                    }

                    return 0;

                default:
                    Console.Error.WriteLine(Usage);
                    return 2;
            }
        }
        catch (OperationCanceledException)
        {
            Console.Error.WriteLine("Stopped. Run the same command again to continue.");
            return 130;
        }
        catch (BlobDockException exception)
        {
            Console.Error.WriteLine(exception.Message);
            return 1;
        }
        catch (HttpRequestException exception)
        {
            Console.Error.WriteLine($"Could not reach {baseUrl}: {exception.Message}");
            return 1;
        }
    }

    private static int Option(string[] args, string name, int fallback)
    {
        var index = Array.IndexOf(args, name);
        return index >= 0 && index + 1 < args.Length && int.TryParse(args[index + 1], out var value) ? value : fallback;
    }
}
