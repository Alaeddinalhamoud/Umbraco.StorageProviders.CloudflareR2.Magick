namespace Umbraco.StorageProviders.CloudflareR2.Magick;

internal sealed class CloudflareR2ImageProcessingException(int statusCode, string message, Exception? inner = null)
    : Exception(message, inner)
{
    public int StatusCode { get; } = statusCode;
}
