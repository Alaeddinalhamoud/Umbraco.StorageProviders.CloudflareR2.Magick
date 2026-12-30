using System.Diagnostics.CodeAnalysis;

/// <summary>
/// Defines the appsettings JSON schema for the Cloudflare R2 Magick image processing configuration.
/// </summary>
[SuppressMessage("Performance", "CA1812:Avoid uninstantiated internal classes", Justification = "Instantiated by the JSON schema generator via reflection.")]
internal sealed class UmbracoStorageProvidersCloudflareR2MagickSchema
{
    /// <summary>
    /// Configuration container for all Umbraco products.
    /// </summary>
    public required UmbracoDefinition Umbraco { get; set; }

    /// <summary>
    /// Represents the configuration container for all Umbraco products.
    /// </summary>
    [SuppressMessage("Performance", "CA1812:Avoid uninstantiated internal classes", Justification = "Instantiated by the JSON schema generator via reflection.")]
    public sealed class UmbracoDefinition
    {
        /// <summary>
        /// Configuration of Umbraco Storage Providers.
        /// </summary>
        public required StorageDefinition Storage { get; set; }
    }

    /// <summary>
    /// Represents the configuration of Umbraco Storage Providers.
    /// </summary>
    [SuppressMessage("Performance", "CA1812:Avoid uninstantiated internal classes", Justification = "Instantiated by the JSON schema generator via reflection.")]
    public sealed class StorageDefinition
    {
        /// <summary>
        /// Configuration of Umbraco Storage Providers - Cloudflare R2.
        /// </summary>
        public required CloudflareR2Definition CloudflareR2 { get; set; }
    }

    /// <summary>
    /// Represents the configuration of Umbraco Storage Providers - Cloudflare R2.
    /// </summary>
    [SuppressMessage("Performance", "CA1812:Avoid uninstantiated internal classes", Justification = "Instantiated by the JSON schema generator via reflection.")]
    public sealed class CloudflareR2Definition
    {
        /// <summary>
        /// Configuration of the Magick.NET image processing integration. This is a sibling of the file system
        /// entries (such as "Media") under <c>Umbraco:Storage:CloudflareR2</c>.
        /// </summary>
        public required Umbraco.StorageProviders.CloudflareR2.Magick.CloudflareR2ImageProcessingOptions ImageProcessing { get; set; }
    }
}
