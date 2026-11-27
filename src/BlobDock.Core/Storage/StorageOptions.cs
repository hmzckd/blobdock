using System.ComponentModel.DataAnnotations;

namespace BlobDock.Core.Storage;

public sealed class StorageOptions
{
    public const string Section = "Storage";

    [Required, Url]
    public string ServiceUrl { get; set; } = "";

    [Required]
    public string AccessKey { get; set; } = "";

    [Required]
    public string SecretKey { get; set; } = "";

    [Required]
    public string Bucket { get; set; } = "blobdock";

    public string Region { get; set; } = "us-east-1";
}
