using System.Buffers.Text;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;

namespace BlobDock.Api.Links;

public enum FileVariant
{
    Original,
    Thumbnail
}

public enum LinkCheck
{
    Valid,
    Invalid,
    Expired
}

public sealed class LinkSigner(IOptionsMonitor<SigningOptions> options, TimeProvider time)
{
    public string CreateQuery(Guid fileId, FileVariant variant, DateTimeOffset expiresAt)
    {
        var current = options.CurrentValue;
        var kid = current.ActiveKeyId;
        var exp = expiresAt.ToUnixTimeSeconds();
        var sig = Sign(current.Keys[kid], fileId, variant, exp);
        return $"v={VariantText(variant)}&exp={exp}&kid={Uri.EscapeDataString(kid)}&sig={sig}";
    }

    public LinkCheck Verify(Guid fileId, string? v, string? exp, string? kid, string? sig, out FileVariant variant)
    {
        variant = FileVariant.Original;
        if (!TryParseVariant(v, out variant)
            || !long.TryParse(exp, NumberStyles.None, CultureInfo.InvariantCulture, out var expires)
            || kid is null
            || sig is null
            || !options.CurrentValue.Keys.TryGetValue(kid, out var key))
        {
            return LinkCheck.Invalid;
        }

        var expected = Base64Url.DecodeFromChars(Sign(key, fileId, variant, expires));
        if (!Base64Url.IsValid(sig, out var length)
            || length != expected.Length
            || !CryptographicOperations.FixedTimeEquals(Base64Url.DecodeFromChars(sig), expected))
        {
            return LinkCheck.Invalid;
        }

        return time.GetUtcNow().ToUnixTimeSeconds() < expires ? LinkCheck.Valid : LinkCheck.Expired;
    }

    public static bool TryParseVariant(string? text, out FileVariant variant)
    {
        switch (text)
        {
            case "original":
                variant = FileVariant.Original;
                return true;
            case "thumbnail":
                variant = FileVariant.Thumbnail;
                return true;
            default:
                variant = FileVariant.Original;
                return false;
        }
    }

    public static string VariantText(FileVariant variant) => variant == FileVariant.Thumbnail ? "thumbnail" : "original";

    private static string Sign(string key, Guid fileId, FileVariant variant, long exp)
    {
        var message = $"{fileId:D}\n{VariantText(variant)}\n{exp.ToString(CultureInfo.InvariantCulture)}";
        var mac = HMACSHA256.HashData(Encoding.UTF8.GetBytes(key), Encoding.UTF8.GetBytes(message));
        return Base64Url.EncodeToString(mac);
    }
}
