using System.Globalization;
using System.Text.Json;
using Amazon.S3;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;
using Umbraco.Cms.Core.Configuration.Models;
using Umbraco.StorageProviders.CloudflareR2.IO;

namespace Umbraco.StorageProviders.CloudflareR2.Magick;

internal sealed class CloudflareR2ImageRequestHandler : ICloudflareR2ImageRequestHandler, IDisposable
{
    private readonly CloudflareR2ImageProcessingOptions _options;
    private readonly ImagingSettings _imaging;
    private readonly ILogger<CloudflareR2ImageRequestHandler> _logger;
    private readonly SemaphoreSlim _operations;
    private readonly SemaphoreSlim _pending;
    private readonly SemaphoreSlim[] _stripes = Enumerable.Range(0, 256).Select(_ => new SemaphoreSlim(1)).ToArray();

    public CloudflareR2ImageRequestHandler(
        IOptions<CloudflareR2ImageProcessingOptions> options,
        IOptions<ImagingSettings> imaging,
        ILogger<CloudflareR2ImageRequestHandler> logger)
    {
        _options = options.Value;
        _imaging = imaging.Value;
        _logger = logger;
        _operations = new SemaphoreSlim(_options.MaxConcurrentOperations);
        _pending = new SemaphoreSlim(_options.MaxConcurrentOperations * 8);
        if (_options.Enabled)
        {
            CloudflareR2MagickRuntime.EnsureInitialized(_options);
        }
    }

    public async Task<bool> TryHandleAsync(CloudflareR2ImageRequestContext context, CancellationToken cancellationToken)
    {
        if (!_options.Enabled || !CloudflareR2ImageCommandParser.HasKnownCommands(context.Query) ||
            !CloudflareR2ImageFormats.IsAllowedInputPath(context.RelativePath, _options) ||
            CloudflareR2ImageFormats.GetInputFormatFromPath(context.RelativePath) == "gif")
        {
            return false;
        }

        if (_imaging.HMACSecretKey is { Length: > 0 } secret &&
            !CloudflareR2ImageCommandParser.IsAuthorized(context, secret))
        {
            context.HttpContext.Response.StatusCode = StatusCodes.Status403Forbidden;
            return true;
        }

        if (!CloudflareR2ImageCommandParser.TryParse(context.Query, _options, out var commands, out _) || commands is null)
        {
            context.HttpContext.Response.StatusCode = StatusCodes.Status400BadRequest;
            return true;
        }

        if (!commands.HasTransform)
        {
            return false;
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(_options.TimeoutSeconds));
        try
        {
            await ServeAsync(context, commands, timeout.Token).ConfigureAwait(false);
        }
        catch (CloudflareR2ImageProcessingException ex)
        {
            _logger.LogDebug("Image transformation returned status {StatusCode}.", ex.StatusCode);
            SetFailure(context.HttpContext, ex.StatusCode);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            SetFailure(context.HttpContext, StatusCodes.Status503ServiceUnavailable);
        }
        catch (Exception ex) when (ex is AmazonS3Exception or HttpRequestException or IOException)
        {
            _logger.LogWarning("Image delivery failed with {FailureType}.", ex.GetType().Name);
            SetFailure(context.HttpContext, StatusCodes.Status502BadGateway);
        }

        return true;
    }

    internal static string GetVariantHash(
        CloudflareR2ObjectMetadata source,
        CloudflareR2ImageRequestCommands commands,
        CloudflareR2ImageProcessingOptions options)
        => CloudflareR2ImageKeyHelper.ComputeSha256Hex(JsonSerializer.Serialize(new
        {
            Algorithm = 1,
            source.Key,
            Version = source.ETag ?? $"{source.LastModified.UtcTicks}:{source.Length}",
            commands.Width,
            commands.Height,
            Format = commands.Format ?? CloudflareR2ImageFormats.Normalize(options.DefaultFormat),
            Quality = commands.Quality ?? options.DefaultQuality,
            Mode = commands.ResizeMode ?? CloudflareR2ResizeMode.Crop,
            Anchor = commands.Anchor ?? CloudflareR2Anchor.Center,
            commands.Crop,
            commands.FocalPoint,
            Background = commands.BackgroundColor ?? options.BackgroundColor,
            commands.AutoOrient,
            commands.CropBeforeResize,
            commands.Filter,
            options.AllowUpscaling,
            options.StripMetadata,
            options.CacheKeyVersion,
        }));

    public void Dispose()
    {
        _operations.Dispose();
        _pending.Dispose();
        foreach (SemaphoreSlim stripe in _stripes)
        {
            stripe.Dispose();
        }
    }

    private async Task ServeAsync(CloudflareR2ImageRequestContext context, CloudflareR2ImageRequestCommands commands, CancellationToken token)
    {
        ICloudflareR2FileSystem storage = context.FileSystem;
        var source = await storage.GetObjectMetadataByKeyAsync(context.ObjectKey, useCache: true, token).ConfigureAwait(false);
        if (source is null)
        {
            SetFailure(context.HttpContext, StatusCodes.Status404NotFound);
            return;
        }

        long limit = (long)_options.MaxInputFileSizeMB * 1024 * 1024;
        if (source.Length > limit)
        {
            SetFailure(context.HttpContext, StatusCodes.Status413PayloadTooLarge);
            return;
        }

        string hash = GetVariantHash(source, commands, _options);
        string format = commands.Format ?? CloudflareR2ImageFormats.Normalize(_options.DefaultFormat);
        string key = CloudflareR2ImageKeyHelper.BuildCacheObjectKey(
            _options.Cache.RootPath,
            CloudflareR2ImageKeyHelper.ComputeSourceHash(source.Key),
            hash,
            CloudflareR2ImageFormats.GetOutputExtension(format));

        if (await TryServeCachedAsync(context, key, token).ConfigureAwait(false))
        {
            return;
        }

        if (!_pending.Wait(0))
        {
            SetFailure(context.HttpContext, StatusCodes.Status503ServiceUnavailable);
            return;
        }

        try
        {
            SemaphoreSlim stripe = _stripes[Convert.ToByte(hash[..2], 16)];
            await stripe.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (await TryServeCachedAsync(context, key, token).ConfigureAwait(false))
                {
                    return;
                }

                await _operations.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    await GenerateAsync(context, source, commands, key, hash, limit, token).ConfigureAwait(false);
                }
                finally
                {
                    _operations.Release();
                }
            }
            finally
            {
                stripe.Release();
            }
        }
        finally
        {
            _pending.Release();
        }
    }

    private async Task GenerateAsync(
        CloudflareR2ImageRequestContext context,
        CloudflareR2ObjectMetadata source,
        CloudflareR2ImageRequestCommands commands,
        string key,
        string hash,
        long limit,
        CancellationToken token)
    {
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        ICloudflareR2FileSystem storage = context.FileSystem;
        var original = await storage.OpenReadByKeyAsync(source.Key, null, null, source.ETag, token).ConfigureAwait(false);
        if (original is null)
        {
            SetFailure(context.HttpContext, StatusCodes.Status404NotFound);
            return;
        }

        await using Stream originalStream = original.Stream;
        string temp = string.IsNullOrWhiteSpace(_options.TempDirectory)
            ? Directory.CreateTempSubdirectory("umbraco-r2-").FullName
            : Directory.CreateDirectory(Path.Combine(_options.TempDirectory, $"umbraco-r2-{Guid.NewGuid():N}")).FullName;
        try
        {
            string input = Path.Combine(temp, "input");
            string output = Path.Combine(temp, "output");
            await using (FileStream destination = File.Create(input))
            {
                var buffer = new byte[64 * 1024];
                long bytes = 0;
                int count;
                while ((count = await originalStream.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
                {
                    bytes += count;
                    if (bytes > limit)
                    {
                        SetFailure(context.HttpContext, StatusCodes.Status413PayloadTooLarge);
                        return;
                    }

                    await destination.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
                }
            }

            var header = new byte[CloudflareR2ImageFormats.SignatureLength];
            int headerLength;
            using (FileStream file = File.OpenRead(input))
            {
                headerLength = file.ReadAtLeast(header, header.Length, false);
            }

            string detected = CloudflareR2ImageProcessor.ValidateInput(input, header.AsSpan(0, headerLength), _options);
            var variant = CloudflareR2ImageProcessor.Process(input, output, detected, commands, _options);
            token.ThrowIfCancellationRequested();
            _logger.LogDebug("Generated R2 image variant in {DurationMs} ms.", stopwatch.ElapsedMilliseconds);

            await using FileStream result = File.OpenRead(output);
            if (_options.Cache.Enabled && variant.Length <= (long)_options.Cache.MaxVariantSizeMB * 1024 * 1024)
            {
                await storage.PutObjectByKeyAsync(key, result, variant.ContentType, _options.Cache.CacheControl, true, token).ConfigureAwait(false);
                if (TryRedirect(context, key))
                {
                    return;
                }

                result.Position = 0;
            }

            await WriteAsync(context, result, variant.ContentType, variant.Length, $"\"{hash}\"", source.LastModified, token).ConfigureAwait(false);
        }
        finally
        {
            try
            {
                Directory.Delete(temp, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning("Could not remove an R2 image temporary directory.");
            }
        }
    }

    private async Task<bool> TryServeCachedAsync(CloudflareR2ImageRequestContext context, string key, CancellationToken token)
    {
        if (!_options.Cache.Enabled)
        {
            return false;
        }

        ICloudflareR2FileSystem storage = context.FileSystem;
        var metadata = await storage.GetObjectMetadataByKeyAsync(key, useCache: true, token).ConfigureAwait(false);
        if (metadata is null)
        {
            return false;
        }

        if (TryRedirect(context, key))
        {
            return true;
        }

        string etag = $"\"{Path.GetFileNameWithoutExtension(key)}\"";
        if (context.IsHeadRequest || IsNotModified(context.HttpContext.Request, etag, metadata.LastModified))
        {
            await WriteAsync(context, Stream.Null, metadata.ContentType, metadata.Length, etag, metadata.LastModified, token).ConfigureAwait(false);
            return true;
        }

        var response = await storage.OpenReadByKeyAsync(key, null, null, metadata.ETag, token).ConfigureAwait(false);
        if (response is null)
        {
            return false;
        }

        _logger.LogDebug("Served a cached R2 image variant.");
        await using Stream stream = response.Stream;
        await WriteAsync(context, stream, metadata.ContentType, metadata.Length, etag, metadata.LastModified, token).ConfigureAwait(false);
        return true;
    }

    private static bool TryRedirect(CloudflareR2ImageRequestContext context, string key)
    {
        var options = context.FileSystem.Options;
        if (options.CdnMode != CloudflareR2CdnMode.DirectPublic || options.PublicUrl is not { Length: > 0 } origin)
        {
            return false;
        }

        context.HttpContext.Response.Headers.CacheControl = "no-store";
        context.HttpContext.Response.Redirect(origin.TrimEnd('/') + "/" + CloudflareR2ImageKeyHelper.EncodePathSegments(key));
        return true;
    }

    private static async Task WriteAsync(
        CloudflareR2ImageRequestContext context,
        Stream stream,
        string contentType,
        long length,
        string etag,
        DateTimeOffset modified,
        CancellationToken token)
    {
        HttpResponse response = context.HttpContext.Response;
        response.Headers.ETag = etag;
        response.Headers.LastModified = modified.ToString("R", CultureInfo.InvariantCulture);
        response.Headers.CacheControl = "private, no-cache";
        response.Headers.XContentTypeOptions = "nosniff";
        if (IsNotModified(context.HttpContext.Request, etag, modified))
        {
            response.StatusCode = StatusCodes.Status304NotModified;
            return;
        }

        response.ContentType = contentType;
        response.ContentLength = length;
        if (!context.IsHeadRequest)
        {
            await stream.CopyToAsync(response.Body, token).ConfigureAwait(false);
        }
    }

    private static bool IsNotModified(HttpRequest request, string etag, DateTimeOffset modified)
    {
        var headers = request.GetTypedHeaders();
        if (headers.IfNoneMatch.Count > 0)
        {
            return headers.IfNoneMatch.Any(value => value == EntityTagHeaderValue.Any || value.Tag == etag);
        }

        return headers.IfModifiedSince is { } since && modified.ToUnixTimeSeconds() <= since.ToUnixTimeSeconds();
    }

    private static void SetFailure(HttpContext context, int status)
    {
        if (context.Response.HasStarted)
        {
            context.Abort();
            return;
        }

        context.Response.Clear();
        context.Response.StatusCode = status;
    }
}




