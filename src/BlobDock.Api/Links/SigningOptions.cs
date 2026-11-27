using Microsoft.Extensions.Options;

namespace BlobDock.Api.Links;

public sealed class SigningOptions
{
    public const string Section = "Signing";
    public const int MinKeyLength = 32;

    public string ActiveKeyId { get; set; } = "";
    public Dictionary<string, string> Keys { get; set; } = [];
    public TimeSpan DefaultLifetime { get; set; } = TimeSpan.FromMinutes(15);
    public TimeSpan MaxLifetime { get; set; } = TimeSpan.FromHours(24);
}

public sealed class SigningOptionsValidator : IValidateOptions<SigningOptions>
{
    public ValidateOptionsResult Validate(string? name, SigningOptions options)
    {
        if (options.Keys.Count == 0)
        {
            return ValidateOptionsResult.Fail("Signing:Keys must contain at least one key.");
        }

        if (!options.Keys.ContainsKey(options.ActiveKeyId))
        {
            return ValidateOptionsResult.Fail("Signing:ActiveKeyId must name one of Signing:Keys.");
        }

        var weak = options.Keys.Where(pair => pair.Value.Length < SigningOptions.MinKeyLength).Select(pair => pair.Key).ToList();
        return weak.Count > 0
            ? ValidateOptionsResult.Fail($"Signing keys must be at least {SigningOptions.MinKeyLength} characters: {string.Join(", ", weak)}.")
            : ValidateOptionsResult.Success;
    }
}
