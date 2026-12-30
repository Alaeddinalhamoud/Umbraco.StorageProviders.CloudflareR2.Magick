using System.ComponentModel;
using System.ComponentModel.DataAnnotations;

namespace Umbraco.StorageProviders.CloudflareR2.Magick;

/// <summary>
/// Options for the Magick.NET on-demand image processing integration.
/// </summary>
/// <remarks>
/// Configuration is bound from <c>Umbraco:Storage:CloudflareR2:ImageProcessing</c>.
/// </remarks>
public sealed class CloudflareR2ImageProcessingOptions : IValidatableObject
{
    /// <summary>
    /// The configuration section name.
    /// </summary>
    public const string SectionName = "Umbraco:Storage:CloudflareR2:ImageProcessing";

    /// <summary>
    /// Gets or sets a value indicating whether on-demand image processing is enabled.
    /// </summary>
    [DefaultValue(true)]
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Gets or sets the default output format used when the request does not specify <c>format</c>.
    /// </summary>
    /// <remarks>
    /// Supported values are <c>webp</c>, <c>jpeg</c>, <c>jpg</c>, <c>png</c> and <c>avif</c> (where the
    /// Magick.NET build supports writing AVIF).
    /// </remarks>
    [DefaultValue("webp")]
    public string DefaultFormat { get; set; } = "webp";

    /// <summary>
    /// Gets or sets the default encoder quality (1-100) used when the request does not specify <c>quality</c>.
    /// </summary>
    [Range(1, 100)]
    [DefaultValue(70)]
    public int DefaultQuality { get; set; } = 70;

    /// <summary>
    /// Gets or sets the maximum allowed output width in pixels.
    /// </summary>
    [Range(1, 16384)]
    [DefaultValue(4096)]
    public int MaxWidth { get; set; } = 4096;

    /// <summary>
    /// Gets or sets the maximum allowed output height in pixels.
    /// </summary>
    [Range(1, 16384)]
    [DefaultValue(4096)]
    public int MaxHeight { get; set; } = 4096;

    /// <summary>
    /// Gets or sets the maximum accepted original image size in megabytes.
    /// </summary>
    [Range(1, 1024)]
    [DefaultValue(25)]
    public int MaxInputFileSizeMB { get; set; } = 25;

    /// <summary>
    /// Gets or sets the maximum number of decoded pixels accepted for an original image.
    /// </summary>
    [Range(1, 200_000_000)]
    [DefaultValue(40_000_000L)]
    public long MaxInputPixels { get; set; } = 40_000_000;

    /// <summary>
    /// Gets or sets the maximum number of concurrent image processing operations in this process.
    /// </summary>
    [Range(1, 64)]
    [DefaultValue(4)]
    public int MaxConcurrentOperations { get; set; } = 4;

    /// <summary>
    /// Gets or sets a value indicating whether images may be upscaled beyond their original dimensions.
    /// </summary>
    [DefaultValue(false)]
    public bool AllowUpscaling { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether EXIF orientation is applied before resizing and cropping.
    /// </summary>
    [DefaultValue(true)]
    public bool AutoOrient { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether metadata (EXIF, XMP, IPTC, comments and profiles) is stripped from generated variants.
    /// </summary>
    [DefaultValue(true)]
    public bool StripMetadata { get; set; } = true;

    /// <summary>
    /// Gets or sets the background color used for padding and for flattening images without alpha support.
    /// </summary>
    [DefaultValue("#FFFFFF")]
    public string BackgroundColor { get; set; } = "#FFFFFF";

    /// <summary>
    /// Gets or sets the input formats accepted for processing. GIF input is bypassed to preserve animation.
    /// </summary>
    public string[] AllowedInputFormats { get; set; } = ["jpeg", "jpg", "png", "webp", "avif", "gif"];

    /// <summary>
    /// Gets or sets the output formats accepted in requests.
    /// </summary>
    public string[] AllowedOutputFormats { get; set; } = ["webp", "jpeg", "jpg", "png", "avif"];

    /// <summary>
    /// Gets or sets the per-image processing timeout in seconds.
    /// </summary>
    [Range(1, 300)]
    [DefaultValue(30)]
    public int TimeoutSeconds { get; set; } = 30;

    /// <summary>
    /// Gets or sets the ImageMagick working memory limit in megabytes.
    /// </summary>
    [Range(16, 8192)]
    [DefaultValue(256)]
    public int MemoryLimitMB { get; set; } = 256;

    /// <summary>
    /// Gets or sets an optional directory used for ImageMagick temporary files.
    /// </summary>
    /// <remarks>
    /// Defaults to a <c>umbraco-cloudflare-r2</c> directory below the operating system temp directory.
    /// Changing this value requires an application restart.
    /// </remarks>
    public string? TempDirectory { get; set; }

    /// <summary>
    /// Gets or sets the version included in variant cache keys. Increment this value to invalidate all generated variants.
    /// </summary>
    [DefaultValue("1")]
    public string CacheKeyVersion { get; set; } = "1";

    /// <summary>
    /// Gets or sets the persistent R2 variant cache options.
    /// </summary>
    public CloudflareR2ImageCacheOptions Cache { get; set; } = new();

    /// <inheritdoc />
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        foreach (ValidationResult result in ValidateString(DefaultFormat, nameof(DefaultFormat)))
        {
            yield return result;
        }

        foreach (ValidationResult result in ValidateString(BackgroundColor, nameof(BackgroundColor), allowColor: true))
        {
            yield return result;
        }

        foreach (ValidationResult result in ValidateString(CacheKeyVersion, nameof(CacheKeyVersion)))
        {
            yield return result;
        }

        foreach (ValidationResult result in ValidateString(Cache?.RootPath, nameof(Cache) + "." + nameof(CloudflareR2ImageCacheOptions.RootPath), allowSeparators: true))
        {
            yield return result;
        }

        foreach (ValidationResult result in ValidateString(Cache?.CacheControl, nameof(Cache) + "." + nameof(CloudflareR2ImageCacheOptions.CacheControl), allowSeparators: true))
        {
            yield return result;
        }

        if (AllowedInputFormats is null || AllowedInputFormats.Length == 0)
        {
            yield return new ValidationResult($"{nameof(AllowedInputFormats)} must contain at least one format.", [nameof(AllowedInputFormats)]);
        }
        else if (AllowedInputFormats.Any(static format => !CloudflareR2ImageFormats.IsInputFormat(format)))
        {
            yield return new ValidationResult($"{nameof(AllowedInputFormats)} contains an unsupported input format.", [nameof(AllowedInputFormats)]);
        }

        if (AllowedOutputFormats is null || AllowedOutputFormats.Length == 0)
        {
            yield return new ValidationResult($"{nameof(AllowedOutputFormats)} must contain at least one format.", [nameof(AllowedOutputFormats)]);
        }
        else if (AllowedOutputFormats.Any(static format => !CloudflareR2ImageFormats.IsOutputFormat(format)))
        {
            yield return new ValidationResult($"{nameof(AllowedOutputFormats)} contains an unsupported output format.", [nameof(AllowedOutputFormats)]);
        }

        if (AllowedOutputFormats is not null && !AllowedOutputFormats.Any(format => CloudflareR2ImageFormats.Normalize(format) == CloudflareR2ImageFormats.Normalize(DefaultFormat ?? string.Empty)))
        {
            yield return new ValidationResult("The default output format must be allowed.", [nameof(DefaultFormat)]);
        }

        if (Cache is not null)
        {
            var cacheResults = new List<ValidationResult>();
            if (!Validator.TryValidateObject(Cache, new ValidationContext(Cache), cacheResults, validateAllProperties: true))
            {
                foreach (ValidationResult result in cacheResults)
                {
                    yield return new ValidationResult(result.ErrorMessage, result.MemberNames.Select(static name => $"{nameof(Cache)}.{name}"));
                }
            }
        }
    }

    private static IEnumerable<ValidationResult> ValidateString(string? value, string memberName, bool allowColor = false, bool allowSeparators = false)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            yield return new ValidationResult($"The {memberName} field is required.", [memberName]);
            yield break;
        }

        if (value.Any(static c => char.IsControl(c)))
        {
            yield return new ValidationResult($"The {memberName} field must not contain control characters.", [memberName]);
            yield break;
        }

        if (!allowColor && !allowSeparators && value.Any(static c => char.IsWhiteSpace(c) || c == '/' || c == '\\'))
        {
            yield return new ValidationResult($"The {memberName} field contains invalid characters.", [memberName]);
        }
    }
}

/// <summary>
/// Options for the persistent R2 variant cache.
/// </summary>
public sealed class CloudflareR2ImageCacheOptions
{
    /// <summary>
    /// Gets or sets a value indicating whether generated variants are stored in R2.
    /// </summary>
    /// <remarks>
    /// When disabled, variants are generated on demand for every request and never persisted. Direct CDN mode
    /// cannot redirect to a cached variant in this case, so variants are served through the application.
    /// </remarks>
    [DefaultValue(true)]
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Gets or sets the object key prefix used to store generated variants.
    /// </summary>
    [DefaultValue("cache/images")]
    public string RootPath { get; set; } = "cache/images";

    /// <summary>
    /// Gets or sets the <c>Cache-Control</c> header applied to generated variants.
    /// </summary>
    /// <remarks>
    /// Variants live at deterministic cache keys derived from the original object key, ETag and processing
    /// parameters. Include a cache buster (<c>v</c>) in URLs if media is replaced while browsers cache variants.
    /// </remarks>
    [DefaultValue("public, max-age=31536000, immutable")]
    public string CacheControl { get; set; } = "public, max-age=31536000, immutable";

    /// <summary>
    /// Gets or sets the maximum accepted variant size in megabytes before it is refused and served directly.
    /// </summary>
    [Range(1, 1024)]
    [DefaultValue(64)]
    public int MaxVariantSizeMB { get; set; } = 64;
}


