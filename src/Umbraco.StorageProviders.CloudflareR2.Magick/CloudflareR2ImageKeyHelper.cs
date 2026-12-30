using System.Security.Cryptography;
using System.Text;

namespace Umbraco.StorageProviders.CloudflareR2.Magick;

/// <summary>
/// Key hashing and validation helpers for the image processing cache.
/// </summary>
internal static class CloudflareR2ImageKeyHelper
{
    private const int MaxObjectKeyBytes = 1024;

    /// <summary>
    /// Normalizes and validates a relative object key path.
    /// </summary>
    /// <param name="path">The path.</param>
    /// <returns>
    /// The normalized path without leading or trailing slashes.
    /// </returns>
    public static string NormalizeRelativePath(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        var normalized = path.Replace('\\', '/').Trim('/');
        if (normalized.Length == 0)
        {
            throw new ArgumentException("The path cannot be empty or the storage root.", nameof(path));
        }

        if (normalized.Length > MaxObjectKeyBytes)
        {
            throw new ArgumentException("The path is too long.", nameof(path));
        }

        int totalBytes = 0;
        foreach (string segment in normalized.Split('/'))
        {
            if (segment.Length == 0 || segment == "." || segment == "..")
            {
                throw new ArgumentException("The path contains an empty or traversal segment.", nameof(path));
            }

            foreach (char c in segment)
            {
                if (c < 0x20 || c == 0x7F)
                {
                    throw new ArgumentException("The path contains a control character.", nameof(path));
                }
            }

            totalBytes += Encoding.UTF8.GetByteCount(segment) + 1;
        }

        if (totalBytes > MaxObjectKeyBytes + 1)
        {
            throw new ArgumentException("The path is too long.", nameof(path));
        }

        return normalized;
    }

    /// <summary>
    /// URL-encodes each segment of an object key while preserving path separators.
    /// </summary>
    /// <param name="relativePath">The relative path.</param>
    /// <returns>
    /// The URL-encoded path.
    /// </returns>
    public static string EncodePathSegments(string relativePath)
    {
        var normalized = relativePath.Replace('\\', '/').Trim('/');
        if (normalized.Length == 0)
        {
            return string.Empty;
        }

        string[] segments = normalized.Split('/');
        for (int i = 0; i < segments.Length; i++)
        {
            segments[i] = Uri.EscapeDataString(segments[i]);
        }

        return string.Join('/', segments);
    }

    /// <summary>
    /// Computes the lowercase hexadecimal SHA-256 hash of a value.
    /// </summary>
    /// <param name="value">The value.</param>
    /// <returns>
    /// The lowercase hexadecimal hash.
    /// </returns>
    public static string ComputeSha256Hex(string value)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();

    /// <summary>
    /// Computes the source hash used to group variants of an original object.
    /// </summary>
    /// <param name="objectKey">The normalized original object key.</param>
    /// <returns>
    /// The lowercase hexadecimal source hash.
    /// </returns>
    public static string ComputeSourceHash(string objectKey)
        => ComputeSha256Hex("source\n" + NormalizeRelativePath(objectKey));

    /// <summary>
    /// Builds the deterministic cache object key for a variant.
    /// </summary>
    /// <param name="cacheRoot">The normalized cache root path.</param>
    /// <param name="sourceHash">The source hash.</param>
    /// <param name="variantHash">The variant hash.</param>
    /// <param name="extension">The variant file extension without a dot.</param>
    /// <returns>
    /// The cache object key.
    /// </returns>
    public static string BuildCacheObjectKey(string cacheRoot, string sourceHash, string variantHash, string extension)
        => $"{cacheRoot}/{sourceHash[..2]}/{sourceHash}/{variantHash}.{extension}";

    /// <summary>
    /// Builds the prefix used to delete every cached variant of an original object.
    /// </summary>
    /// <param name="cacheRoot">The normalized cache root path.</param>
    /// <param name="sourceHash">The source hash.</param>
    /// <returns>
    /// The cache prefix ending with a slash.
    /// </returns>
    public static string BuildCacheSourcePrefix(string cacheRoot, string sourceHash)
        => $"{cacheRoot}/{sourceHash[..2]}/{sourceHash}/";
}
