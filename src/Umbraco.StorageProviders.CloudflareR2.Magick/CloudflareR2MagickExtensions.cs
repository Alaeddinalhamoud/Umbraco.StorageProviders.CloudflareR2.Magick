using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Umbraco.Cms.Core.Media;
using Umbraco.StorageProviders.CloudflareR2;
using Umbraco.StorageProviders.CloudflareR2.IO;
using Umbraco.StorageProviders.CloudflareR2.Magick;

namespace Umbraco.Cms.Core.DependencyInjection;

/// <summary>Registers the optional Magick.NET image pipeline for Cloudflare R2 media.</summary>
public static class CloudflareR2MagickExtensions
{
    /// <summary>Registers Magick.NET after the Cloudflare R2 media file system.</summary>
    /// <param name="builder">The Umbraco builder.</param>
    /// <returns>The Umbraco builder.</returns>
    public static IUmbracoBuilder AddCloudflareR2MagickImageProcessing(this IUmbracoBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        IServiceCollection services = builder.Services;
        if (services.Any(descriptor => descriptor.ServiceType == typeof(CloudflareR2ImageRequestHandler)))
        {
            return builder;
        }

        if (!services.Any(descriptor => descriptor.ServiceType == typeof(ICloudflareR2FileSystem)))
        {
            throw new InvalidOperationException("Register the Cloudflare R2 media file system before Magick.NET.");
        }

        services.AddOptions<CloudflareR2ImageProcessingOptions>()
            .BindConfiguration(CloudflareR2ImageProcessingOptions.SectionName)
            .ValidateDataAnnotations()
            .Validate<IOptionsMonitor<CloudflareR2FileSystemOptions>>(ValidateCacheRoot, "Image cache and media prefixes must be separate.")
            .ValidateOnStart();

        services.AddSingleton<CloudflareR2ImageRequestHandler>();
        services.TryAddSingleton<ICloudflareR2ImageRequestHandler>(provider => provider.GetRequiredService<CloudflareR2ImageRequestHandler>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ICloudflareR2ObjectChangeHandler, CloudflareR2ImageCacheInvalidator>());
        services.Replace(ServiceDescriptor.Singleton<IImageUrlGenerator, CloudflareR2ImageUrlGenerator>());
        services.Replace(ServiceDescriptor.Singleton<IImageDimensionExtractor, CloudflareR2ImageDimensionExtractor>());
        return builder;
    }

    private static bool ValidateCacheRoot(CloudflareR2ImageProcessingOptions images, IOptionsMonitor<CloudflareR2FileSystemOptions> storage)
    {
        if (!images.Enabled || !images.Cache.Enabled)
        {
            return true;
        }

        var media = storage.Get(CloudflareR2FileSystemOptions.MediaFileSystemName);
        string root = (string.IsNullOrWhiteSpace(media.RootPath) ? media.VirtualPath : media.RootPath).Replace('\\', '/').Trim('/');
        string cache;
        try
        {
            cache = CloudflareR2ImageKeyHelper.NormalizeRelativePath(images.Cache.RootPath);
        }
        catch (ArgumentException)
        {
            return false;
        }

        return root.Length > 0 && cache == images.Cache.RootPath &&
            !cache.Equals(root, StringComparison.OrdinalIgnoreCase) &&
            !cache.StartsWith(root + "/", StringComparison.OrdinalIgnoreCase) &&
            !root.StartsWith(cache + "/", StringComparison.OrdinalIgnoreCase);
    }
}
