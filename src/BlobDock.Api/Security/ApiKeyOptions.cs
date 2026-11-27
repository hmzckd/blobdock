using System.ComponentModel.DataAnnotations;

namespace BlobDock.Api.Security;

public sealed class ApiKeyOptions
{
    public const string Section = "ApiKey";
    public const string HeaderName = "X-Api-Key";

    [Required, MinLength(16)]
    public string Key { get; set; } = "";
}
