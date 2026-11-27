using BlobDock.Api.Downloads;

namespace BlobDock.Tests;

public sealed class HttpRangeTests
{
    [Theory]
    [InlineData("bytes=0-9", 0, 9)]
    [InlineData("bytes=990-", 990, 999)]
    [InlineData("bytes=-5", 995, 999)]
    [InlineData("bytes=995-5000", 995, 999)]
    [InlineData("bytes=-5000", 0, 999)]
    public void Satisfiable_ranges_are_clamped_to_the_file(string header, long from, long to)
    {
        var (kind, range) = HttpRange.Parse(header, 1000);

        Assert.Equal(RangeKind.Satisfiable, kind);
        Assert.Equal(new HttpRange(from, to), range);
    }

    [Theory]
    [InlineData("bytes=1000-")]
    [InlineData("bytes=5000-6000")]
    [InlineData("bytes=-0")]
    public void Ranges_outside_the_file_are_unsatisfiable(string header)
    {
        Assert.Equal(RangeKind.Unsatisfiable, HttpRange.Parse(header, 1000).Kind);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("items=0-9")]
    [InlineData("bytes=0-1,5-6")]
    [InlineData("bytes=9-1")]
    [InlineData("bytes=abc")]
    [InlineData("bytes=-")]
    public void Missing_multiple_or_malformed_ranges_are_ignored(string? header)
    {
        Assert.Equal(RangeKind.None, HttpRange.Parse(header, 1000).Kind);
    }
}
