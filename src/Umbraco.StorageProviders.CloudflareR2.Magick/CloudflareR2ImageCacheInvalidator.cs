using Amazon.S3;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Umbraco.StorageProviders.CloudflareR2.IO;

namespace Umbraco.StorageProviders.CloudflareR2.Magick;

internal sealed class CloudflareR2ImageCacheInvalidator(
    IOptions<CloudflareR2ImageProcessingOptions> options,
    ILogger<CloudflareR2ImageCacheInvalidator> logger) : ICloudflareR2ObjectChangeHandler
{
    public async Task HandleAsync(ICloudflareR2FileSystem fileSystem, IReadOnlyList<CloudflareR2ObjectChange> changes, CancellationToken cancellationToken)
    {
        if (!options.Value.Enabled || !options.Value.Cache.Enabled)
        {
            return;
        }

        foreach (CloudflareR2ObjectChange change in changes)
        {
            if (change.Kind != CloudflareR2ObjectChangeKind.Deleted ||
                !CloudflareR2ImageFormats.IsAllowedInputPath(change.ObjectKey, options.Value))
            {
                continue;
            }

            string prefix = CloudflareR2ImageKeyHelper.BuildCacheSourcePrefix(
                options.Value.Cache.RootPath, CloudflareR2ImageKeyHelper.ComputeSourceHash(change.ObjectKey));
            try
            {
                await fileSystem.DeleteObjectsByPrefixAsync(prefix, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is AmazonS3Exception or HttpRequestException or IOException)
            {
                logger.LogWarning("R2 image cache cleanup failed with {FailureType}.", ex.GetType().Name);
            }
        }
    }
}

