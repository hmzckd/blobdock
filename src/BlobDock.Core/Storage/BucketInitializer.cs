using Amazon.S3;
using Amazon.S3.Util;
using Microsoft.Extensions.Options;

namespace BlobDock.Core.Storage;

public sealed class BucketInitializer(IAmazonS3 s3, IOptions<StorageOptions> options)
{
    public async Task EnsureBucketAsync(CancellationToken cancellationToken = default)
    {
        var bucket = options.Value.Bucket;
        if (!await AmazonS3Util.DoesS3BucketExistV2Async(s3, bucket))
        {
            await s3.PutBucketAsync(bucket, cancellationToken);
        }
    }
}
