using System.Net;

namespace BlobDock.Cli;

public sealed class Retry(int attempts = 5, Func<TimeSpan, CancellationToken, Task>? delay = null)
{
    private readonly Func<TimeSpan, CancellationToken, Task> _delay = delay ?? Task.Delay;

    public static TimeSpan Backoff(int attempt) =>
        TimeSpan.FromSeconds(Math.Pow(2, attempt - 1)) + TimeSpan.FromMilliseconds(Random.Shared.Next(0, 250));

    public async Task<HttpResponseMessage> SendAsync(
        HttpClient http,
        Func<HttpRequestMessage> create,
        CancellationToken ct,
        bool retryUnprocessable = false,
        HttpCompletionOption completion = HttpCompletionOption.ResponseContentRead)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var response = await http.SendAsync(create(), completion, ct);
                if (attempt == attempts || !IsTransient(response.StatusCode, retryUnprocessable))
                {
                    return response;
                }

                response.Dispose();
            }
            catch (HttpRequestException) when (attempt < attempts)
            {
            }

            await _delay(Backoff(attempt), ct);
        }
    }

    private static bool IsTransient(HttpStatusCode status, bool retryUnprocessable) =>
        (int)status >= 500
        || status is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests
        || (retryUnprocessable && status == HttpStatusCode.UnprocessableEntity);
}
