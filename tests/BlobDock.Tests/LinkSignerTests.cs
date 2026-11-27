using BlobDock.Api.Links;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace BlobDock.Tests;

public sealed class LinkSignerTests
{
    private static readonly Guid FileId = Guid.CreateVersion7();
    private const string KeyOne = "first-signing-key-0123456789abcdef";
    private const string KeyTwo = "second-signing-key-0123456789abcdef";

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 11, 27, 12, 0, 0, TimeSpan.Zero));

    private LinkSigner Signer(string activeKeyId, params (string Kid, string Key)[] keys) =>
        new(new FixedOptionsMonitor<SigningOptions>(new SigningOptions
        {
            ActiveKeyId = activeKeyId,
            Keys = keys.ToDictionary(k => k.Kid, k => k.Key)
        }), _clock);

    private static Dictionary<string, string> Parse(string query) =>
        query.Split('&').Select(pair => pair.Split('=', 2)).ToDictionary(p => p[0], p => Uri.UnescapeDataString(p[1]));

    private static LinkCheck Check(LinkSigner signer, Guid fileId, Dictionary<string, string> q) =>
        signer.Verify(fileId, q["v"], q["exp"], q["kid"], q["sig"], out _);

    [Fact]
    public void A_fresh_link_is_valid_and_names_its_variant()
    {
        var signer = Signer("k1", ("k1", KeyOne));
        var q = Parse(signer.CreateQuery(FileId, FileVariant.Thumbnail, _clock.GetUtcNow().AddMinutes(15)));

        Assert.Equal(LinkCheck.Valid, signer.Verify(FileId, q["v"], q["exp"], q["kid"], q["sig"], out var variant));
        Assert.Equal(FileVariant.Thumbnail, variant);
        Assert.Equal("k1", q["kid"]);
    }

    [Fact]
    public void A_link_is_expired_once_its_time_has_passed()
    {
        var signer = Signer("k1", ("k1", KeyOne));
        var q = Parse(signer.CreateQuery(FileId, FileVariant.Original, _clock.GetUtcNow().AddMinutes(15)));

        _clock.Advance(TimeSpan.FromMinutes(15));

        Assert.Equal(LinkCheck.Expired, Check(signer, FileId, q));
    }

    [Theory]
    [InlineData("exp")]
    [InlineData("v")]
    [InlineData("sig")]
    [InlineData("kid")]
    public void Changing_any_part_of_the_link_makes_it_invalid(string field)
    {
        var signer = Signer("k1", ("k1", KeyOne));
        var q = Parse(signer.CreateQuery(FileId, FileVariant.Thumbnail, _clock.GetUtcNow().AddMinutes(15)));

        q[field] = field switch
        {
            "exp" => (long.Parse(q["exp"]) + 3600).ToString(),
            "v" => "original",
            "sig" => "A" + q["sig"][1..],
            _ => "k9"
        };

        Assert.Equal(LinkCheck.Invalid, Check(signer, FileId, q));
    }

    [Fact]
    public void A_link_for_one_file_does_not_open_another()
    {
        var signer = Signer("k1", ("k1", KeyOne));
        var q = Parse(signer.CreateQuery(FileId, FileVariant.Original, _clock.GetUtcNow().AddMinutes(15)));

        Assert.Equal(LinkCheck.Invalid, Check(signer, Guid.CreateVersion7(), q));
    }

    [Fact]
    public void Missing_or_garbage_values_are_invalid()
    {
        var signer = Signer("k1", ("k1", KeyOne));

        Assert.Equal(LinkCheck.Invalid, signer.Verify(FileId, null, null, null, null, out _));
        Assert.Equal(LinkCheck.Invalid, signer.Verify(FileId, "original", "-5", "k1", "abc", out _));
        Assert.Equal(LinkCheck.Invalid, signer.Verify(FileId, "original", "99999999999", "k1", "%%%", out _));
    }

    [Fact]
    public void Old_links_keep_working_after_rotation_while_the_old_key_is_kept()
    {
        var before = Signer("k1", ("k1", KeyOne));
        var q = Parse(before.CreateQuery(FileId, FileVariant.Original, _clock.GetUtcNow().AddMinutes(15)));

        var rotated = Signer("k2", ("k1", KeyOne), ("k2", KeyTwo));
        var retired = Signer("k2", ("k2", KeyTwo));

        Assert.Equal(LinkCheck.Valid, Check(rotated, FileId, q));
        Assert.Equal("k2", Parse(rotated.CreateQuery(FileId, FileVariant.Original, _clock.GetUtcNow().AddMinutes(1)))["kid"]);
        Assert.Equal(LinkCheck.Invalid, Check(retired, FileId, q));
    }

    [Fact]
    public void The_validator_rejects_missing_unknown_and_short_keys()
    {
        var validator = new SigningOptionsValidator();

        Assert.True(validator.Validate(null, new SigningOptions { ActiveKeyId = "k1" }).Failed);
        Assert.True(validator.Validate(null, new SigningOptions { ActiveKeyId = "k2", Keys = { ["k1"] = KeyOne } }).Failed);
        Assert.True(validator.Validate(null, new SigningOptions { ActiveKeyId = "k1", Keys = { ["k1"] = "short" } }).Failed);
        Assert.True(validator.Validate(null, new SigningOptions { ActiveKeyId = "k1", Keys = { ["k1"] = KeyOne } }).Succeeded);
    }

    private sealed class FixedOptionsMonitor<T>(T value) : IOptionsMonitor<T>
    {
        public T CurrentValue => value;
        public T Get(string? name) => value;
        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }
}
