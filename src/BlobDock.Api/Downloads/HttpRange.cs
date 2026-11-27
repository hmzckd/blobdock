using System.Globalization;

namespace BlobDock.Api.Downloads;

public enum RangeKind
{
    None,
    Satisfiable,
    Unsatisfiable
}

public readonly record struct HttpRange(long From, long To)
{
    public long Length => To - From + 1;

    public static (RangeKind Kind, HttpRange Range) Parse(string? header, long size)
    {
        const string prefix = "bytes=";
        if (string.IsNullOrWhiteSpace(header)
            || !header.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            || header.Contains(','))
        {
            return (RangeKind.None, default);
        }

        var spec = header[prefix.Length..].Trim();
        var dash = spec.IndexOf('-');
        if (dash < 0)
        {
            return (RangeKind.None, default);
        }

        var first = spec[..dash];
        var last = spec[(dash + 1)..];

        if (first.Length == 0)
        {
            if (!TryParse(last, out var suffix))
            {
                return (RangeKind.None, default);
            }

            return suffix == 0
                ? (RangeKind.Unsatisfiable, default)
                : (RangeKind.Satisfiable, new HttpRange(Math.Max(0, size - suffix), size - 1));
        }

        if (!TryParse(first, out var from))
        {
            return (RangeKind.None, default);
        }

        var to = size - 1;
        if (last.Length > 0)
        {
            if (!TryParse(last, out to) || to < from)
            {
                return (RangeKind.None, default);
            }
        }

        return from >= size
            ? (RangeKind.Unsatisfiable, default)
            : (RangeKind.Satisfiable, new HttpRange(from, Math.Min(to, size - 1)));
    }

    private static bool TryParse(string text, out long value) =>
        long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value);
}
