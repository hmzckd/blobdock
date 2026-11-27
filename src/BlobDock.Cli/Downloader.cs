using System.Net;
using System.Net.Http.Headers;

namespace BlobDock.Cli;

public sealed class Downloader(HttpClient http, Retry retry, Action<string> log)
{
    public const string CheckpointSuffix = ".blobdock-download";

    public static string CheckpointPath(string target) => target + CheckpointSuffix;

    public async Task DownloadAsync(string url, string target, CancellationToken ct)
    {
        var checkpointPath = CheckpointPath(target);
        var offset = 0L;
        string? etag = null;
        if (File.Exists(target) && File.Exists(checkpointPath))
        {
            offset = new FileInfo(target).Length;
            etag = (await File.ReadAllTextAsync(checkpointPath, ct)).Trim();
            log($"Resuming at byte {offset}");
        }

        using var response = await retry.SendAsync(http, () =>
        {
            var request = new HttpRequestMessage(HttpMethod.Get, url);
            if (etag is not null)
            {
                request.Headers.Range = new RangeHeaderValue(offset, null);
                request.Headers.IfRange = new RangeConditionHeaderValue(new EntityTagHeaderValue(etag));
            }

            return request;
        }, ct, completion: HttpCompletionOption.ResponseHeadersRead);

        if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable && etag is not null)
        {
            File.Delete(checkpointPath);
            log("Already complete");
            return;
        }

        if (!response.IsSuccessStatusCode)
        {
            throw new BlobDockException(response.StatusCode,
                $"{(int)response.StatusCode} {response.ReasonPhrase}: {await response.Content.ReadAsStringAsync(ct)}");
        }

        var append = response.StatusCode == HttpStatusCode.PartialContent;
        if (!append && etag is not null)
        {
            log("The file changed on the server; starting again");
        }

        if (response.Headers.ETag is { } newTag)
        {
            await File.WriteAllTextAsync(checkpointPath, newTag.Tag, ct);
        }

        await using (var output = new FileStream(target, append ? FileMode.Append : FileMode.Create, FileAccess.Write))
        await using (var body = await response.Content.ReadAsStreamAsync(ct))
        {
            await body.CopyToAsync(output, ct);
        }

        File.Delete(checkpointPath);
        log($"Saved {target} ({new FileInfo(target).Length} bytes)");
    }
}
