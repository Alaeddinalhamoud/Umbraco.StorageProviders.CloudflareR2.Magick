using System.Drawing;
using ImageMagick;
using Microsoft.Extensions.Options;
using Umbraco.Cms.Core.Media;

namespace Umbraco.StorageProviders.CloudflareR2.Magick;

/// <summary>
/// Extracts image dimensions using Magick.NET without decoding pixel data.
/// </summary>
public sealed class CloudflareR2ImageDimensionExtractor : IImageDimensionExtractor
{
    private readonly CloudflareR2ImageProcessingOptions _options;
    private readonly string[] _supportedFileTypes;

    /// <summary>
    /// Initializes a new instance of the <see cref="CloudflareR2ImageDimensionExtractor"/> class.
    /// </summary>
    /// <param name="options">The image processing options.</param>
    public CloudflareR2ImageDimensionExtractor(IOptions<CloudflareR2ImageProcessingOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options.Value;
        var formats = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string format in _options.AllowedInputFormats)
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
    public Size? GetDimensions(Stream stream)
    {
        if (stream is null)
        {
            return null;
        }

        try
        {
            CloudflareR2MagickRuntime.EnsureInitialized(_options);
            if (!stream.CanSeek)
            {
                return null;
            }

            long position = stream.Position;
            Span<byte> signature = stackalloc byte[CloudflareR2ImageFormats.SignatureLength];
            int count = stream.ReadAtLeast(signature, signature.Length, false);
            stream.Position = position;
            string? format = CloudflareR2ImageFormats.DetectFormat(signature[..count]);
            if (format is null || !_options.AllowedInputFormats.Any(value => CloudflareR2ImageFormats.Normalize(value) == format))
            {
                return null;
            }

            var info = new MagickImageInfo(stream, new MagickReadSettings { Format = CloudflareR2ImageProcessor.ToMagickFormat(format) });
            if (info.Width == 0 || info.Height == 0 || info.Width > int.MaxValue || info.Height > int.MaxValue)
            {
                return null;
            }

            if ((ulong)info.Width * info.Height > (ulong)_options.MaxInputPixels)
            {
                return null;
            }

            bool rotated = info.Orientation is Orientation.LeftTop or Orientation.RightTop or Orientation.RightBottom or Orientation.LeftBottom;
            return rotated
                ? new Size((int)info.Height, (int)info.Width)
                : new Size((int)info.Width, (int)info.Height);
        }
        catch (Exception ex) when (ex is MagickException or ArgumentException or IOException or NotSupportedException)
        {
            return null;
        }
    }
}

