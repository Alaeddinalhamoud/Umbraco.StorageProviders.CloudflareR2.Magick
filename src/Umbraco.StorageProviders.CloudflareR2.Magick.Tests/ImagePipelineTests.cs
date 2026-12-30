using System.Collections.Concurrent;
using ImageMagick;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Umbraco.Cms.Core.Configuration.Models;
using Umbraco.Cms.Core.Models;
using Umbraco.StorageProviders.CloudflareR2.IO;
using Xunit;

namespace Umbraco.StorageProviders.CloudflareR2.Magick.Tests;

public class ImagePipelineTests
{
    [Fact]
    public async Task ConcurrentVariantRequestsGenerateOnceAndReuseValidators()
    {
        var settings = new CloudflareR2ImageProcessingOptions();
        using var handler = new CloudflareR2ImageRequestHandler(
            Options.Create(settings), Options.Create(new ImagingSettings()), NullLogger<CloudflareR2ImageRequestHandler>.Instance);
        using var image = new MagickImage(MagickColors.Transparent, 100, 80);
        byte[] original = image.ToByteArray(MagickFormat.Png);
        var stored = new ConcurrentDictionary<string, byte[]>();
        const string source = "media/a.png";
        int originalReads = 0;
        var storage = new Mock<ICloudflareR2FileSystem>();
        storage.SetupGet(value => value.Options).Returns(new CloudflareR2FileSystemOptions());
        storage.Setup(value => value.GetObjectMetadataByKeyAsync(It.IsAny<string>(), true, It.IsAny<CancellationToken>()))
            .ReturnsAsync((string key, bool _, CancellationToken _) => key == source
                ? Metadata(key, original, "original", "image/png")
                : stored.TryGetValue(key, out byte[]? bytes) ? Metadata(key, bytes, "variant", "image/webp") : null);
        storage.Setup(value => value.OpenReadByKeyAsync(It.IsAny<string>(), null, null, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string key, long? _, long? _, string _, CancellationToken _) =>
            {
                if (key == source)
                {
                    Interlocked.Increment(ref originalReads);
                }

                byte[] bytes = key == source ? original : stored[key];
                return new CloudflareR2GetObjectResult(new MemoryStream(bytes), bytes.Length);
            });
        storage.Setup(value => value.PutObjectByKeyAsync(It.IsAny<string>(), It.IsAny<Stream>(), "image/webp", It.IsAny<string>(), true, It.IsAny<CancellationToken>()))
            .Returns(async (string key, Stream stream, string _, string _, bool _, CancellationToken token) =>
            {
                using var buffer = new MemoryStream();
                await stream.CopyToAsync(buffer, token);
                stored[key] = buffer.ToArray();
            });

        var first = Request(storage.Object, "?width=30&height=20&rmode=crop&rxy=0.25,0.75");
        var second = Request(storage.Object, "?width=30&height=20&rmode=crop&rxy=0.25,0.75");
        await Task.WhenAll(handler.TryHandleAsync(first, default), handler.TryHandleAsync(second, default));
        Assert.Equal(1, originalReads);
        Assert.Single(stored);
        Assert.Equal(200, first.HttpContext.Response.StatusCode);
        Assert.Equal(first.HttpContext.Response.Headers.ETag, second.HttpContext.Response.Headers.ETag);
        first.HttpContext.Response.Body.Position = 0;
        using var output = new MagickImage(first.HttpContext.Response.Body);
        Assert.Equal(MagickFormat.WebP, output.Format);
        Assert.Equal(30U, output.Width);
        Assert.Equal(20U, output.Height);
        Assert.True(output.HasAlpha);

        var conditional = Request(storage.Object, "?width=30&height=20&rmode=crop&rxy=0.25,0.75");
        conditional.HttpContext.Request.Headers.IfNoneMatch = first.HttpContext.Response.Headers.ETag;
        await handler.TryHandleAsync(conditional, default);
        Assert.Equal(304, conditional.HttpContext.Response.StatusCode);
    }

    [Fact]
    public void CacheKeyChangesWithSourceVersionAndQuality()
    {
        var settings = new CloudflareR2ImageProcessingOptions();
        var original = Metadata("media/a.png", [1], "first", "image/png");
        var replacement = Metadata("media/a.png", [2], "second", "image/png");
        var commands = new CloudflareR2ImageRequestCommands { Width = 30 };
        string hash = CloudflareR2ImageRequestHandler.GetVariantHash(original, commands, settings);
        Assert.NotEqual(hash, CloudflareR2ImageRequestHandler.GetVariantHash(replacement, commands, settings));
        Assert.NotEqual(hash, CloudflareR2ImageRequestHandler.GetVariantHash(original, new() { Width = 30, Quality = 80 }, settings));
    }

    [Theory]
    [InlineData("?width=99999")]
    [InlineData("?rxy=NaN,0.5")]
    [InlineData("?format=svg")]
    public void InvalidQueriesAreRejected(string query)
    {
        var request = Request(Mock.Of<ICloudflareR2FileSystem>(), query);
        Assert.False(CloudflareR2ImageCommandParser.TryParse(request.Query, new(), out _, out _));
    }

    [Fact]
    public void GeneratedCropUrlPassesAuthorization()
    {
        var storage = Mock.Of<ICloudflareR2FileSystem>(value => value.Options == new CloudflareR2FileSystemOptions());
        var imaging = new ImagingSettings { HMACSecretKey = [1, 2, 3, 4] };
        var generator = new CloudflareR2ImageUrlGenerator(Options.Create(new CloudflareR2ImageProcessingOptions()),
            Options.Create(imaging), storage);
        string url = generator.GetImageUrl(new ImageUrlGenerationOptions("/media/a.png")
        {
            Width = 30,
            Height = 20,
        })!;
        var request = Request(storage, url[url.IndexOf('?')..]);
        Assert.True(CloudflareR2ImageCommandParser.IsAuthorized(request, imaging.HMACSecretKey));
    }

    [Fact]
    public void RejectsUnrecognizedImageContentBeforeDecode()
    {
        var exception = Assert.Throws<CloudflareR2ImageProcessingException>(() =>
            CloudflareR2ImageProcessor.ValidateInput("unused", "<svg />"u8, new()));
        Assert.Equal(400, exception.StatusCode);
    }

    [Fact]
    public void AppliesExifOrientationBeforeRemovingMetadata()
    {
        var settings = new CloudflareR2ImageProcessingOptions();
        CloudflareR2MagickRuntime.EnsureInitialized(settings);
        DirectoryInfo folder = Directory.CreateTempSubdirectory();
        try
        {
            string input = Path.Combine(folder.FullName, "original.jpg");
            string output = Path.Combine(folder.FullName, "result.webp");
            using var image = new MagickImage(MagickColors.Coral, 40, 20);
            var profile = new ExifProfile();
            profile.SetValue(ExifTag.Orientation, (ushort)6);
            image.SetProfile(profile);
            image.Orientation = Orientation.RightTop;
            image.Write(input, MagickFormat.Jpeg);

            Assert.Equal(Orientation.RightTop, new MagickImageInfo(input).Orientation);
            var result = CloudflareR2ImageProcessor.Process(input, output, "jpeg", new(), settings);
            using var encoded = new MagickImage(output);
            Assert.Equal("image/webp", result.ContentType);
            Assert.Equal(20U, encoded.Width);
            Assert.Equal(40U, encoded.Height);
            Assert.Null(encoded.GetExifProfile());
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task DeletePurgesOnlyThatSourcesVariantPrefix()
    {
        const string key = "media/nested/example.jpg";
        var storage = new Mock<ICloudflareR2FileSystem>(MockBehavior.Strict);
        string hash = CloudflareR2ImageKeyHelper.ComputeSourceHash(key);
        string prefix = $"cache/images/{hash[..2]}/{hash}/";
        storage.Setup(value => value.DeleteObjectsByPrefixAsync(prefix, It.IsAny<CancellationToken>())).ReturnsAsync(3);
        var handler = new CloudflareR2ImageCacheInvalidator(
            Options.Create(new CloudflareR2ImageProcessingOptions()), NullLogger<CloudflareR2ImageCacheInvalidator>.Instance);
        await handler.HandleAsync(storage.Object, [new(key, CloudflareR2ObjectChangeKind.Deleted)], default);
        storage.VerifyAll();
    }

    [Fact]
    public void CdnCropUrlIsRewrittenToApplicationBeforeSigning()
    {
        const string cdn = "https://media.example.com/assets/";
        var storage = new Mock<ICloudflareR2FileSystem>();
        storage.SetupGet(value => value.Options).Returns(new CloudflareR2FileSystemOptions { PublicUrl = "https://media.example.com" });
        storage.SetupGet(value => value.RootPath).Returns("assets");
        storage.Setup(value => value.GetRelativePath(cdn + "a.png")).Returns("a.png");
        storage.Setup(value => value.GetUrl("a.png")).Returns("/media/a.png");
        var imaging = new ImagingSettings { HMACSecretKey = [1, 2, 3, 4] };
        var generator = new CloudflareR2ImageUrlGenerator(Options.Create(new CloudflareR2ImageProcessingOptions()),
            Options.Create(imaging), storage.Object);
        string? url = generator.GetImageUrl(new ImageUrlGenerationOptions(cdn + "a.png") { Width = 30 });
        Assert.StartsWith("/media/a.png?width=30&hmac=", url, StringComparison.Ordinal);
    }

    private static CloudflareR2ImageRequestContext Request(ICloudflareR2FileSystem storage, string query)
    {
        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Get;
        context.Request.Path = "/media/a.png";
        context.Request.QueryString = new QueryString(query);
        context.Response.Body = new MemoryStream();
        return new CloudflareR2ImageRequestContext(context, storage, "a.png", "media/a.png", context.Request.Query);
    }

    private static CloudflareR2ObjectMetadata Metadata(string key, byte[] bytes, string etag, string type)
        => new(key, bytes.Length, etag, DateTimeOffset.UnixEpoch, type, "private");
}



