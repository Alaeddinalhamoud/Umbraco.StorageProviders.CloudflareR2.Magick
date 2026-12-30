using System.Globalization;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using Umbraco.Cms.Core.Configuration.Models;
using Umbraco.Cms.Core.Media;
using Umbraco.Cms.Core.Models;
using Umbraco.StorageProviders.CloudflareR2.IO;

namespace Umbraco.StorageProviders.CloudflareR2.Magick;

/// <summary>
/// Generates Umbraco-compatible image URLs for the Magick.NET image processing pipeline.
/// </summary>
/// <remarks>
/// The query parameter order and HMAC calculation match Umbraco 17's ImageSharp URL generator so existing
/// <c>MediaUrl()</c>, <c>GetCropUrl()</c>, Image Cropper, media picker and Delivery API consumers keep working.
/// </remarks>
public sealed class CloudflareR2ImageUrlGenerator : IImageUrlGenerator
{
    private readonly ImagingSettings _imagingSettings;
    private readonly ICloudflareR2FileSystem _storage;
    private readonly string[] _supportedFileTypes;

    /// <summary>
    /// Initializes a new instance of the <see cref="CloudflareR2ImageUrlGenerator"/> class.
    /// </summary>
    /// <param name="options">The image processing options.</param>
    /// <param name="imagingSettings">The Umbraco imaging settings.</param>
    /// <param name="storage">The R2 media file system.</param>
    public CloudflareR2ImageUrlGenerator(
        IOptions<CloudflareR2ImageProcessingOptions> options,
        IOptions<ImagingSettings> imagingSettings, ICloudflareR2FileSystem storage)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(imagingSettings);

        _imagingSettings = imagingSettings.Value;
        _storage = storage;
        var formats = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string format in options.Value.AllowedInputFormats)
        {
            var normalized = CloudflareR2ImageFormats.Normalize(format);
            formats.Add(normalized == "jpeg" ? "jpg" : normalized);
            if (normalized == "jpeg")
            {
                formats.Add("jpeg");
            }
        }

        _supportedFileTypes = [.. formats];
    }

    /// <inheritdoc />
    public IEnumerable<string> SupportedImageFileTypes => _supportedFileTypes;

    /// <inheritdoc />
    public string? GetImageUrl(ImageUrlGenerationOptions options)
    {
        if (options?.ImageUrl is null)
        {
            return null;
        }

        var query = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, StringValues> furtherOptions = QueryHelpers.ParseQuery(options.FurtherOptions ?? string.Empty);

        if (options.Crop is not null)
        {
            query.Add(
                "cc",
                FormattableString.Invariant($"{options.Crop.Left},{options.Crop.Top},{options.Crop.Right},{options.Crop.Bottom}"));
        }

        if (options.FocalPoint is not null)
        {
            query.Add(
                "rxy",
                FormattableString.Invariant($"{options.FocalPoint.Left},{options.FocalPoint.Top}"));
        }

        if (options.ImageCropMode.HasValue)
        {
            query.Add("rmode", options.ImageCropMode.Value.ToString().ToLowerInvariant());
        }

        if (options.ImageCropAnchor.HasValue)
        {
            query.Add("ranchor", options.ImageCropAnchor.Value.ToString().ToLowerInvariant());
        }

        if (options.Width.HasValue)
        {
            query.Add("width", options.Width.Value.ToString(CultureInfo.InvariantCulture));
        }

        if (options.Height.HasValue)
        {
            query.Add("height", options.Height.Value.ToString(CultureInfo.InvariantCulture));
        }

        if (furtherOptions.Remove("format", out StringValues format))
        {
            query.Add("format", format.ToString());
        }

        if (options.Quality.HasValue)
        {
            query.Add("quality", options.Quality.Value.ToString(CultureInfo.InvariantCulture));
        }

        foreach (KeyValuePair<string, StringValues> item in furtherOptions)
        {
            query.TryAdd(item.Key, item.Value.ToString());
        }

        if (!string.IsNullOrEmpty(options.CacheBusterValue))
        {
            query["v"] = options.CacheBusterValue;
        }

        string url = options.ImageUrl;
        if (Uri.TryCreate(url, UriKind.Absolute, out Uri? source) &&
            Uri.TryCreate(_storage.Options.PublicUrl?.TrimEnd('/') + "/", UriKind.Absolute, out Uri? origin) &&
            origin.IsBaseOf(source))
        {
            string prefix = new Uri(origin, CloudflareR2ImageKeyHelper.EncodePathSegments(_storage.RootPath) + "/").AbsolutePath;
            if (source.AbsolutePath.StartsWith(prefix, StringComparison.Ordinal))
            {
                url = _storage.GetUrl(_storage.GetRelativePath(url)) + source.Query;
            }
        }

        if (_imagingSettings.HMACSecretKey is { Length: > 0 } secret)
        {
            string unsigned = QueryHelpers.AddQueryString(url, query);
            string hmac = CloudflareR2ImageCommandParser.ComputeGeneratedUrlHmac(unsigned, secret);
            if (!string.IsNullOrEmpty(hmac))
            {
                query["hmac"] = hmac;
            }
        }

        return QueryHelpers.AddQueryString(url, query);
    }
}



