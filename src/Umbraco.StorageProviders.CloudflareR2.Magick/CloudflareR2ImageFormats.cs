using System.Text;

namespace Umbraco.StorageProviders.CloudflareR2.Magick;

/// <summary>
/// Format metadata and content signature detection for Magick image processing.
/// </summary>
internal static class CloudflareR2ImageFormats
{
    /// <summary>
    /// The maximum number of header bytes read for content signature validation.
    /// </summary>
    public const int SignatureLength = 512;

    /// <summary>
    /// Normalizes a format or extension name.
    /// </summary>
    /// <param name="value">The format name.</param>
    /// <returns>
    /// The normalized lowercase format name.
    /// </returns>
    public static string Normalize(string value)
    {
        ArgumentNullException.ThrowIfNull(value);

        var normalized = value.Trim().TrimStart('.').ToLowerInvariant();
        return normalized switch
        {
            "jpg" => "jpeg",
            _ => normalized,
        };
    }

    /// <summary>
    /// Determines whether the input format is supported.
    /// </summary>
    /// <param name="format">The format name or extension.</param>
    /// <returns>
    /// <c>true</c> when the format is an accepted input format.
    /// </returns>
    public static bool IsInputFormat(string? format)
    {
        if (string.IsNullOrWhiteSpace(format))
        {
            return false;
        }

        return Normalize(format) is "jpeg" or "png" or "webp" or "avif" or "gif";
    }

    /// <summary>
    /// Determines whether the output format is supported.
    /// </summary>
    /// <param name="format">The format name or extension.</param>
    /// <returns>
    /// <c>true</c> when the format is an accepted output format.
    /// </returns>
    public static bool IsOutputFormat(string? format)
    {
        if (string.IsNullOrWhiteSpace(format))
        {
            return false;
        }

        return Normalize(format) is "jpeg" or "png" or "webp" or "avif";
    }

    /// <summary>
    /// Gets the file extension (without a dot) for a normalized output format.
    /// </summary>
    /// <param name="normalizedFormat">The normalized output format.</param>
    /// <returns>
    /// The file extension.
    /// </returns>
    public static string GetOutputExtension(string normalizedFormat) => normalizedFormat switch
    {
        "jpeg" => "jpg",
        "png" => "png",
        "webp" => "webp",
        "avif" => "avif",
        _ => throw new ArgumentOutOfRangeException(nameof(normalizedFormat)),
    };

    /// <summary>
    /// Gets the MIME content type for a normalized output format.
    /// </summary>
    /// <param name="normalizedFormat">The normalized output format.</param>
    /// <returns>
    /// The MIME content type.
    /// </returns>
    public static string GetOutputContentType(string normalizedFormat) => normalizedFormat switch
    {
        "jpeg" => "image/jpeg",
        "png" => "image/png",
        "webp" => "image/webp",
        "avif" => "image/avif",
        _ => throw new ArgumentOutOfRangeException(nameof(normalizedFormat)),
    };

    /// <summary>
    /// Gets the output format from a file extension when the extension is supported.
    /// </summary>
    /// <param name="path">The file path.</param>
    /// <returns>
    /// The normalized format, or <c>null</c> when the extension is not an accepted input image format.
    /// </returns>
    public static string? GetInputFormatFromPath(string path)
    {
        var extension = Path.GetExtension(path).TrimStart('.').ToLowerInvariant();
        if (extension.Length == 0 || !IsInputFormat(extension))
        {
            return null;
        }

        return Normalize(extension);
    }

    /// <summary>
    /// Detects an accepted image format from its content signature.
    /// </summary>
    /// <param name="header">The first bytes of the file.</param>
    /// <returns>
    /// The normalized format, or <c>null</c> when the signature is not an accepted image format.
    /// </returns>
    public static string? DetectFormat(ReadOnlySpan<byte> header)
    {
        if (header.Length >= 3 && header[0] == 0xFF && header[1] == 0xD8 && header[2] == 0xFF)
        {
            return "jpeg";
        }

        if (header.Length >= 8 &&
            header[0] == 0x89 && header[1] == 0x50 && header[2] == 0x4E && header[3] == 0x47 &&
            header[4] == 0x0D && header[5] == 0x0A && header[6] == 0x1A && header[7] == 0x0A)
        {
            return "png";
        }

        if (header.Length >= 12 &&
            header[0] == 'R' && header[1] == 'I' && header[2] == 'F' && header[3] == 'F' &&
            header[8] == 'W' && header[9] == 'E' && header[10] == 'B' && header[11] == 'P')
        {
            return "webp";
        }

        if (header.Length >= 6 &&
            header[0] == 'G' && header[1] == 'I' && header[2] == 'F' && header[3] == '8' &&
            (header[4] == '7' || header[4] == '9') && header[5] == 'a')
        {
            return "gif";
        }

        if (header.Length >= 12 &&
            header[4] == 'f' && header[5] == 't' && header[6] == 'y' && header[7] == 'p')
        {
            ReadOnlySpan<byte> majorBrand = header.Slice(8, 4);
            if (IsAvifBrand(majorBrand))
            {
                return "avif";
            }

            uint boxSize = (uint)((header[0] << 24) | (header[1] << 16) | (header[2] << 8) | header[3]);
            int limit = (int)Math.Min(boxSize == 0 || boxSize > (uint)header.Length ? header.Length : boxSize, header.Length);
            for (int offset = 16; offset + 4 <= limit; offset += 4)
            {
                if (IsAvifBrand(header.Slice(offset, 4)))
                {
                    return "avif";
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Determines whether an extension is an allowed image extension for the supplied options.
    /// </summary>
    /// <param name="path">The file path.</param>
    /// <param name="options">The processing options.</param>
    /// <returns>
    /// <c>true</c> when the path has an allowed image extension.
    /// </returns>
    public static bool IsAllowedInputPath(string path, CloudflareR2ImageProcessingOptions options)
    {
        var format = GetInputFormatFromPath(path);
        if (format is null)
        {
            return false;
        }

        return options.AllowedInputFormats.Any(allowed => Normalize(allowed) == format);
    }

    private static bool IsAvifBrand(ReadOnlySpan<byte> brand)
        => brand.SequenceEqual("avif"u8) || brand.SequenceEqual("avis"u8);

    /// <summary>
    /// Encodes a configured color or other ASCII value without exposure to control characters.
    /// </summary>
    /// <param name="value">The value.</param>
    /// <returns>
    /// The value encoded as UTF-8 bytes.
    /// </returns>
    public static byte[] EncodeUtf8(string value) => Encoding.UTF8.GetBytes(value);
}
