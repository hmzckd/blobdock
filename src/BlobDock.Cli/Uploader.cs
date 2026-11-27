using System.Buffers;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace BlobDock.Cli;

public sealed record UploadCheckpoint(Guid UploadId, long Size, DateTime LastWriteTimeUtc, int PartSize, string Sha256);

public sealed class Uploader(BlobDockClient client, Action<string> log)
{
    public const string CheckpointSuffix = ".blobdock-upload";

    public static string CheckpointPath(string path) => path + CheckpointSuffix;

    public async Task<CompletedFile> UploadAsync(
        string path,
        int partSize,
        int parallelism,
        CancellationToken ct,
        Action<int>? partUploaded = null)
    {
        var info = new FileInfo(path);
        var checkpoint = await ResumeOrStartAsync(info, partSize, ct);
        var state = await WaitWhileCompletingAsync(checkpoint.UploadId, ct);
        if (state is { Status: "COMPLETED", FileId: { } doneId })
        {
            File.Delete(CheckpointPath(path));
            return new CompletedFile(doneId, info.Length, checkpoint.Sha256);
        }

        log($"Upload {checkpoint.UploadId}: {state.PartCount - state.MissingParts.Length}/{state.PartCount} parts already there");

        using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read, FileOptions.Asynchronous);
        await Parallel.ForEachAsync(
            state.MissingParts,
            new ParallelOptions { MaxDegreeOfParallelism = parallelism, CancellationToken = ct },
            async (partNumber, token) =>
            {
                await SendPartAsync(handle, checkpoint, info.Length, partNumber, token);
                log($"Part {partNumber}/{state.PartCount} uploaded");
                partUploaded?.Invoke(partNumber);
            });

        var file = await client.CompleteAsync(checkpoint.UploadId, checkpoint.Sha256, ct);
        File.Delete(CheckpointPath(path));
        log($"File {file.FileId} stored ({file.Size} bytes, sha256 {file.Sha256})");
        return file;
    }

    private async Task<UploadCheckpoint> ResumeOrStartAsync(FileInfo info, int partSize, CancellationToken ct)
    {
        var checkpointPath = CheckpointPath(info.FullName);
        if (File.Exists(checkpointPath))
        {
            var saved = JsonSerializer.Deserialize<UploadCheckpoint>(await File.ReadAllTextAsync(checkpointPath, ct));
            if (saved is not null && saved.Size == info.Length && saved.LastWriteTimeUtc == info.LastWriteTimeUtc)
            {
                try
                {
                    var state = await WaitWhileCompletingAsync(saved.UploadId, ct);
                    if (state.Status is "IN_PROGRESS" or "COMPLETED")
                    {
                        log($"Resuming upload {saved.UploadId}");
                        return saved;
                    }
                }
                catch (BlobDockException exception) when (exception.Status == HttpStatusCode.NotFound)
                {
                }
            }
        }

        log($"Hashing {info.Name} ({info.Length} bytes)");
        string sha256;
        await using (var stream = info.OpenRead())
        {
            sha256 = Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, ct));
        }

        var started = await client.StartUploadAsync(info.Name, info.Length, partSize, ContentTypes.For(info.Name), ct);
        var checkpoint = new UploadCheckpoint(started.UploadId, info.Length, info.LastWriteTimeUtc, started.PartSize, sha256);
        await File.WriteAllTextAsync(checkpointPath, JsonSerializer.Serialize(checkpoint), ct);
        log($"Started upload {started.UploadId} with {started.PartCount} parts");
        return checkpoint;
    }

    private async Task<UploadState> WaitWhileCompletingAsync(Guid uploadId, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            var state = await client.GetUploadAsync(uploadId, ct);
            if (state.Status != "COMPLETING" || attempt == 30)
            {
                return state;
            }

            log("The server is still joining the parts; waiting");
            await Task.Delay(TimeSpan.FromSeconds(2), ct);
        }
    }

    private async Task SendPartAsync(SafeFileHandle handle, UploadCheckpoint checkpoint, long size, int partNumber, CancellationToken ct)
    {
        var offset = (long)(partNumber - 1) * checkpoint.PartSize;
        var length = (int)Math.Min(checkpoint.PartSize, size - offset);
        var buffer = ArrayPool<byte>.Shared.Rent(length);
        try
        {
            var read = 0;
            while (read < length)
            {
                read += await RandomAccess.ReadAsync(handle, buffer.AsMemory(read, length - read), offset + read, ct);
            }

            var part = buffer.AsMemory(0, length);
            var sha256 = Convert.ToHexStringLower(SHA256.HashData(part.Span));
            await client.PutPartAsync(checkpoint.UploadId, partNumber, part, sha256, ct);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }
}

public static class ContentTypes
{
    private static readonly Dictionary<string, string> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        [".png"] = "image/png",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".gif"] = "image/gif",
        [".webp"] = "image/webp",
        [".pdf"] = "application/pdf",
        [".txt"] = "text/plain",
        [".mp4"] = "video/mp4",
        [".zip"] = "application/zip"
    };

    public static string For(string fileName) =>
        Known.GetValueOrDefault(Path.GetExtension(fileName), "application/octet-stream");
}
