using System.Globalization;
using ImageMagick;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;

namespace Umbraco.StorageProviders.CloudflareR2.Magick;

/// <summary>
/// Resize modes compatible with the Umbraco/ImageSharp <c>rmode</c> query parameter.
/// </summary>
internal enum CloudflareR2ResizeMode
{
    Crop,
    Max,
    Stretch,
    Pad,
    BoxPad,
    Min,
}

/// <summary>
/// Anchor positions compatible with the Umbraco/ImageSharp <c>ranchor</c> query parameter.
/// </summary>
internal enum CloudflareR2Anchor
{
    Center,
    Top,
    Right,
    Bottom,
    Left,
    TopLeft,
    TopRight,
    BottomLeft,
    BottomRight,
}

/// <summary>
/// A validated image transformation request parsed from Umbraco-compatible query parameters.
/// </summary>
internal sealed class CloudflareR2ImageRequestCommands
{
    public int? Width { get; init; }

    public int? Height { get; init; }

    public int? Quality { get; init; }

    public string? Format { get; init; }

    public bool FormatSpecified { get; init; }

    public CloudflareR2ResizeMode? ResizeMode { get; init; }

    public CloudflareR2Anchor? Anchor { get; init; }

    public float[]? Crop { get; init; }

    public float[]? FocalPoint { get; init; }

    public string? BackgroundColor { get; init; }

    public bool AutoOrient { get; init; } = true;

    public bool CropBeforeResize { get; init; }

    public FilterType? Filter { get; init; }

    public bool HasTransform
        => Width is > 0 || Height is > 0 || FormatSpecified || Quality.HasValue || Crop is not null ||
           FocalPoint is not null || ResizeMode.HasValue || Anchor.HasValue || BackgroundColor is not null;

    public bool HasCrop => Crop is not null && Crop.Length == 4 && !(Crop[0] == 0f && Crop[1] == 0f && Crop[2] == 0f && Crop[3] == 0f);
}

/// <summary>
/// Parses and authorizes Umbraco image query parameters without ImageSharp.
/// </summary>
internal static class CloudflareR2ImageCommandParser
{
    /// <summary>
    /// The commands known to the Umbraco ImageSharp processors and accepted in HMAC calculation.
    /// </summary>
    private static readonly HashSet<string> _knownCommands = new(StringComparer.OrdinalIgnoreCase)
    {
        "cc", "orient", "width", "height", "rxy", "rmode", "rsampler", "ranchor", "rcolor", "compand",
        "format", "quality", "bgcolor", "autoorient",
    };

    /// <summary>
    /// Parses request commands.
    /// </summary>
    /// <param name="query">The request query collection.</param>
    /// <param name="options">The processing options.</param>
    /// <param name="commands">The parsed commands when successful.</param>
    /// <param name="error">The validation error when parsing fails.</param>
    /// <returns>
    /// <c>true</c> when the commands are valid; otherwise <c>false</c>.
    /// </returns>
    public static bool TryParse(IQueryCollection query, CloudflareR2ImageProcessingOptions options, out CloudflareR2ImageRequestCommands? commands, out string? error)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(options);
        commands = null;
        error = null;

        var orderedKeys = GetOrderedLastValues(query);
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (KeyValuePair<string, string?> pair in orderedKeys)
        {
            if (pair.Value is not null)
            {
                values[pair.Key] = pair.Value;
            }
        }

        int? width = null;
        if (TryGet(values, "width", out string? widthText))
        {
            if (!uint.TryParse(widthText, NumberStyles.None, CultureInfo.InvariantCulture, out uint widthValue))
            {
                error = "The width parameter is invalid.";
                return false;
            }

            if (widthValue > 0)
            {
                if (widthValue > (uint)options.MaxWidth)
                {
                    error = "The requested width exceeds the configured maximum.";
                    return false;
                }

                width = (int)widthValue;
            }
        }

        int? height = null;
        if (TryGet(values, "height", out string? heightText))
        {
            if (!uint.TryParse(heightText, NumberStyles.None, CultureInfo.InvariantCulture, out uint heightValue))
            {
                error = "The height parameter is invalid.";
                return false;
            }

            if (heightValue > 0)
            {
                if (heightValue > (uint)options.MaxHeight)
                {
                    error = "The requested height exceeds the configured maximum.";
                    return false;
                }

                height = (int)heightValue;
            }
        }

        int? quality = null;
        if (TryGet(values, "quality", out string? qualityText))
        {
            if (!int.TryParse(qualityText, NumberStyles.None, CultureInfo.InvariantCulture, out int qualityValue) ||
                qualityValue is < 1 or > 100)
            {
                error = "The quality parameter is invalid.";
                return false;
            }

            quality = qualityValue;
        }

        string? format = null;
        bool formatSpecified = false;
        if (TryGet(values, "format", out string? formatText))
        {
            var normalizedFormat = CloudflareR2ImageFormats.Normalize(formatText);
            if (!CloudflareR2ImageFormats.IsOutputFormat(normalizedFormat) ||
                !options.AllowedOutputFormats.Any(allowed => CloudflareR2ImageFormats.Normalize(allowed) == normalizedFormat))
            {
                error = "The requested image format is not supported.";
                return false;
            }

            format = normalizedFormat;
            formatSpecified = true;
        }

        CloudflareR2ResizeMode? resizeMode = null;
        if (TryGet(values, "rmode", out string? modeText))
        {
            modeText = modeText.ToLowerInvariant() switch
            {
                "fit" => "max",
                "fill" => "crop",
                _ => modeText,
            };
            if (!Enum.TryParse(modeText, true, out CloudflareR2ResizeMode mode) || !Enum.IsDefined(mode))
            {
                error = "The rmode parameter is invalid.";
                return false;
            }

            resizeMode = mode;
        }

        CloudflareR2Anchor? anchor = null;
        if (TryGet(values, "ranchor", out string? anchorText))
        {
            if (!Enum.TryParse(anchorText, true, out CloudflareR2Anchor anchorValue) || !Enum.IsDefined(anchorValue))
            {
                error = "The ranchor parameter is invalid.";
                return false;
            }

            anchor = anchorValue;
        }

        float[]? crop = null;
        if (TryGet(values, "cc", out string? cropText))
        {
            if (!TryParseFloatArray(cropText, 4, out float[]? cropValues))
            {
                error = "The cc parameter is invalid.";
                return false;
            }

            for (int i = 0; i < cropValues.Length; i++)
            {
                if (!float.IsFinite(cropValues[i]))
                {
                    error = "The cc parameter is invalid.";
                    return false;
                }

                cropValues[i] = Math.Clamp(cropValues[i], 0f, 1f);
            }

            if (!(cropValues[0] == 0f && cropValues[1] == 0f && cropValues[2] == 0f && cropValues[3] == 0f))
            {
                crop = cropValues;
            }
        }

        float[]? focalPoint = null;
        if (TryGet(values, "rxy", out string? focalText))
        {
            if (!TryParseFloatArray(focalText, 2, out float[]? focalValues) ||
                !float.IsFinite(focalValues[0]) || !float.IsFinite(focalValues[1]))
            {
                error = "The rxy parameter is invalid.";
                return false;
            }

            focalValues[0] = Math.Clamp(focalValues[0], 0f, 1f);
            focalValues[1] = Math.Clamp(focalValues[1], 0f, 1f);
            focalPoint = focalValues;
        }

        string? backgroundColor = null;
        if (TryGet(values, "rcolor", out string? colorText))
        {
            if (!IsSafeColorValue(colorText))
            {
                error = "The rcolor parameter is invalid.";
                return false;
            }

            backgroundColor = colorText;
        }

        FilterType? filter = null;
        if (TryGet(values, "rsampler", out string? samplerText))
        {
            filter = samplerText.ToLowerInvariant() switch
            {
                "nearest" or "nearestneighbor" => FilterType.Point,
                "box" => FilterType.Box,
                "mitchell" or "mitchellnetravali" => FilterType.Mitchell,
                "catmull" or "catmullrom" => FilterType.Catrom,
                "lanczos2" => FilterType.Lanczos2,
                "lanczos3" => FilterType.Lanczos,
                "lanczos5" => FilterType.LanczosSharp,
                "lanczos8" => FilterType.LanczosRadius,
                "welch" => FilterType.Welch,
                "robidoux" => FilterType.Robidoux,
                "robidouxsharp" => FilterType.RobidouxSharp,
                "spline" => FilterType.Spline,
                "triangle" => FilterType.Triangle,
                "hermite" => FilterType.Hermite,
                _ => FilterType.Cubic,
            };
        }

        bool autoOrient = options.AutoOrient;
        if (TryGet(values, "orient", out string? orientText))
        {
            if (!bool.TryParse(orientText, out bool orientValue))
            {
                error = "The orient parameter is invalid.";
                return false;
            }

            autoOrient = options.AutoOrient && orientValue;
        }

        if (TryGet(values, "autoorient", out string? autoOrientText))
        {
            if (!bool.TryParse(autoOrientText, out bool autoOrientValue))
            {
                error = "The autoorient parameter is invalid.";
                return false;
            }

            autoOrient = options.AutoOrient && autoOrientValue;
        }

        if (TryGet(values, "compand", out string? compandText) && !bool.TryParse(compandText, out _))
        {
            error = "The compand parameter is invalid.";
            return false;
        }

        int cropIndex = -1;
        int resizeIndex = -1;
        for (int i = 0; i < orderedKeys.Count; i++)
        {
            var key = orderedKeys[i].Key;
            if (cropIndex < 0 && string.Equals(key, "cc", StringComparison.OrdinalIgnoreCase))
            {
                cropIndex = i;
            }

            if (resizeIndex < 0 && (string.Equals(key, "width", StringComparison.OrdinalIgnoreCase) || string.Equals(key, "height", StringComparison.OrdinalIgnoreCase)))
            {
                resizeIndex = i;
            }
        }

        commands = new CloudflareR2ImageRequestCommands
        {
            Width = width,
            Height = height,
            Quality = quality,
            Format = format,
            FormatSpecified = formatSpecified,
            ResizeMode = resizeMode,
            Anchor = anchor,
            Crop = crop,
            FocalPoint = focalPoint,
            BackgroundColor = backgroundColor,
            AutoOrient = autoOrient,
            CropBeforeResize = cropIndex >= 0 && resizeIndex >= 0 && cropIndex < resizeIndex,
            Filter = filter,
        };
        return true;
    }

    /// <summary>
    /// Determines whether the request carries sanitized known commands that require HMAC authorization.
    /// </summary>
    /// <param name="query">The request query collection.</param>
    /// <returns>
    /// <c>true</c> when known commands are present.
    /// </returns>
    public static bool HasKnownCommands(IQueryCollection query)
    {
        foreach (KeyValuePair<string, StringValues> item in query)
        {
            if (_knownCommands.Contains(item.Key) && item.Value.Count > 0 && item.Value[item.Value.Count - 1] is not null)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Validates the request HMAC token when an HMAC secret is configured.
    /// </summary>
    /// <param name="context">The image request context.</param>
    /// <param name="secret">The configured HMAC secret.</param>
    /// <returns>
    /// <c>true</c> when the request is authorized; otherwise <c>false</c>.
    /// </returns>
    public static bool IsAuthorized(CloudflareR2ImageRequestContext context, byte[] secret)
    {
        if (secret.Length == 0)
        {
            return true;
        }

        List<KeyValuePair<string, string?>> sanitized = GetSanitizedCommands(context.Query);
        if (sanitized.Count == 0)
        {
            return true;
        }

        string? supplied = null;
        if (context.Query.TryGetValue("hmac", out StringValues hmacValues) && hmacValues.Count > 0)
        {
            supplied = hmacValues[hmacValues.Count - 1];
        }

        if (string.IsNullOrEmpty(supplied))
        {
            return false;
        }

        QueryString queryString = QueryString.Create(sanitized.Select(static pair => new KeyValuePair<string, string?>(pair.Key, pair.Value)));
        string value = BuildRelativeLowercase(
            context.HttpContext.Request.PathBase,
            context.HttpContext.Request.Path,
            queryString);
        string expected = ComputeHmac(value, secret);

        return FixedTimeEqualsHex(expected, supplied);
    }

    /// <summary>
    /// Computes the HMAC token for a generated relative image URL.
    /// </summary>
    /// <param name="relativeUrl">The relative image URL.</param>
    /// <param name="secret">The HMAC secret.</param>
    /// <returns>
    /// The HMAC token, or an empty string when no known command is present.
    /// </returns>
    public static string ComputeGeneratedUrlHmac(string relativeUrl, byte[] secret)
    {
        if (secret.Length == 0)
        {
            return string.Empty;
        }

        var baseUri = new Uri("http://localhost/", UriKind.Absolute);
        var uri = new Uri(baseUri, relativeUrl);
        PathString path = PathString.FromUriComponent(uri);
        QueryString queryString = QueryString.FromUriComponent(uri);
        var query = new QueryCollection(Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(queryString.Value));
        List<KeyValuePair<string, string?>> sanitized = GetSanitizedCommands(query);
        if (sanitized.Count == 0)
        {
            return string.Empty;
        }

        string value = BuildRelativeLowercase(
            PathString.Empty,
            path,
            QueryString.Create(sanitized.Select(static pair => new KeyValuePair<string, string?>(pair.Key, pair.Value))));
        return ComputeHmac(value, secret);
    }

    /// <summary>
    /// Builds the invariant lowercase relative URI used for HMAC calculation.
    /// </summary>
    /// <param name="pathBase">The path base.</param>
    /// <param name="path">The path.</param>
    /// <param name="queryString">The query string.</param>
    /// <returns>
    /// The lowercased relative URI.
    /// </returns>
    internal static string BuildRelativeLowercase(PathString pathBase, PathString path, QueryString queryString)
    {
        var pathBaseValue = pathBase.ToUriComponent();
        var pathValue = path.ToUriComponent();
        if (pathValue.Length > 0 && pathBaseValue.Length > 0 && pathBaseValue.EndsWith('/'))
        {
            pathBaseValue = pathBaseValue[..^1];
        }

        var combined = pathBaseValue + pathValue;
        if (combined.Length == 0)
        {
            combined = "/";
        }

        return (combined + queryString.ToUriComponent()).ToLowerInvariant();
    }

    /// <summary>
    /// Computes the lowercase hexadecimal HMAC-SHA256 over ASCII bytes.
    /// </summary>
    /// <param name="value">The value.</param>
    /// <param name="secret">The secret.</param>
    /// <returns>
    /// The lowercase hexadecimal HMAC.
    /// </returns>
    internal static string ComputeHmac(string value, byte[] secret)
    {
        byte[] hash = System.Security.Cryptography.HMACSHA256.HashData(secret, System.Text.Encoding.ASCII.GetBytes(value));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static bool FixedTimeEqualsHex(string expected, string supplied)
    {
        if (expected.Length != supplied.Length)
        {
            return false;
        }

        return System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
            System.Text.Encoding.ASCII.GetBytes(expected.ToLowerInvariant()),
            System.Text.Encoding.ASCII.GetBytes(supplied.ToLowerInvariant()));
    }

    private static List<KeyValuePair<string, string?>> GetSanitizedCommands(IQueryCollection query)
    {
        List<KeyValuePair<string, string?>> ordered = GetOrderedLastValues(query);
        var result = new List<KeyValuePair<string, string?>>();
        foreach (KeyValuePair<string, string?> pair in ordered)
        {
            if (pair.Value is null || !_knownCommands.Contains(pair.Key))
            {
                continue;
            }

            int existing = result.FindIndex(item => string.Equals(item.Key, pair.Key, StringComparison.OrdinalIgnoreCase));
            if (existing >= 0)
            {
                result[existing] = pair;
            }
            else
            {
                result.Add(pair);
            }
        }

        return result;
    }

    private static List<KeyValuePair<string, string?>> GetOrderedLastValues(IQueryCollection query)
    {
        var result = new List<KeyValuePair<string, string?>>();
        foreach (KeyValuePair<string, StringValues> item in query)
        {
            if (item.Value.Count == 0)
            {
                continue;
            }

            string? value = item.Value[item.Value.Count - 1];
            int existing = result.FindIndex(pair => string.Equals(pair.Key, item.Key, StringComparison.OrdinalIgnoreCase));
            if (existing >= 0)
            {
                result[existing] = new KeyValuePair<string, string?>(item.Key, value);
            }
            else
            {
                result.Add(new KeyValuePair<string, string?>(item.Key, value));
            }
        }

        return result;
    }

    private static bool TryGet(Dictionary<string, string> values, string key, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out string? value)
    {
        if (values.TryGetValue(key, out string? found))
        {
            value = found;
            return true;
        }

        value = null;
        return false;
    }

    private static bool TryParseFloatArray(string value, int expectedCount, out float[] result)
    {
        result = Array.Empty<float>();
        string[] parts = value.Split(',');
        if (parts.Length != expectedCount)
        {
            return false;
        }

        var parsed = new float[expectedCount];
        for (int i = 0; i < expectedCount; i++)
        {
            if (!float.TryParse(parts[i].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out parsed[i]))
            {
                return false;
            }
        }

        result = parsed;
        return true;
    }

    private static bool IsSafeColorValue(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 64)
        {
            return false;
        }

        if (value.Any(static c => char.IsControl(c)))
        {
            return false;
        }

        try
        {
            _ = new MagickColor(value.Trim());
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or MagickException)
        {
            return false;
        }
    }
}


