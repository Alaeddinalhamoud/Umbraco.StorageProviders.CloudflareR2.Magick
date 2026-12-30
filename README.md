# Magick.NET image processing for Umbraco on Cloudflare R2

`StorageProviders.Umbraco.CloudflareR2.Magick` adds on-demand resizing, cropping and format conversion to the Cloudflare R2 media provider. Magick.NET processes the original image and can store the generated variants in the same R2 bucket.

| Umbraco CMS | Application target framework |
| --- | --- |
| 17 or 18 | `net10.0` |
| 19 | `net11.0` |

Use the latest patch release available for your Umbraco version. Follow the [Cloudflare R2 storage provider setup](https://github.com/Alaeddinalhamoud/Umbraco.StorageProviders.CloudflareR2#readme) to configure the bucket, credentials and media delivery mode.

## Install and register

Run this command from the Umbraco application project. The package depends on `StorageProviders.Umbraco.CloudflareR2` 1.0.0 or later.

```console
dotnet add package StorageProviders.Umbraco.CloudflareR2.Magick --version 1.0.1
```

In `Program.cs`, register Magick.NET after the R2 media filesystem and before `.Build()`. Both extensions are in the `Umbraco.Cms.Core.DependencyInjection` namespace.

```csharp
builder.CreateUmbracoBuilder()
    .AddBackOffice()
    .AddWebsite()
    .AddCloudflareR2MediaFileSystem()
    .AddCloudflareR2MagickImageProcessing()
    .AddComposers()
    .Build();
```

Use Umbraco's existing `GetCropUrl` helpers to generate image URLs. The integration supports resize modes, crop coordinates, focal points and output format and quality options. When Umbraco's imaging HMAC is configured, use the generated URLs so the transformation parameters are signed.

## Configure image processing

Image processing and the R2 variant cache are enabled by default. Override settings under `Umbraco:Storage:CloudflareR2:ImageProcessing`, alongside the provider's `Media` settings.

```json
{
  "Umbraco": {
    "Storage": {
      "CloudflareR2": {
        "ImageProcessing": {
          "DefaultFormat": "webp",
          "DefaultQuality": 70,
          "Cache": {
            "Enabled": true,
            "RootPath": "cache/images"
          }
        }
      }
    }
  }
}
```

- Output formats include WebP, JPEG and PNG, plus AVIF where supported by the Magick.NET build. GIF requests pass through to preserve animation.
- Defaults limit output dimensions to 4096 × 4096 pixels, input files to 25 MB and decoded input to 40 million pixels. Up to four transformations run concurrently per application process.
- EXIF orientation is applied and metadata is stripped by default. Upscaling is disabled by default.

## Deliver and cache variants

- **`ApplicationProxied`** serves variants through the application and works with a private bucket.
- **`DirectPublic`** redirects to the public R2 origin when a variant is available in the cache. If you disable the cache, the application generates and serves each variant on demand.
- Keep the cache prefix separate from the media prefix. For example, use `cache/images` for variants and `media` for originals. Grant the application's R2 credentials read, write and delete access to the variant objects.
- Replacing or deleting originals through the provider invalidates their persisted variants. Increment `CacheKeyVersion` to start using new cache keys after a global processing change. Use versioned image URLs when replacing media that browsers may have cached.

## Build and test

Use the .NET 11 SDK and install the .NET 10 and .NET 11 ASP.NET Core runtimes. Make the base provider's NuGet package available on a configured feed. The default test run uses Umbraco 17 and 19. The second command exercises Umbraco 18.

```console
dotnet test src/Umbraco.StorageProviders.CloudflareR2.Magick.Tests
dotnet test src/Umbraco.StorageProviders.CloudflareR2.Magick.Tests -f net10.0 -p:UmbracoNet10PackageVersion=18.0.0
```

## Project links

- [Source repository](https://github.com/Alaeddinalhamoud/Umbraco.StorageProviders.CloudflareR2.Magick)
- [Report an issue](https://github.com/Alaeddinalhamoud/Umbraco.StorageProviders.CloudflareR2.Magick/issues)
- [Release notes](https://github.com/Alaeddinalhamoud/Umbraco.StorageProviders.CloudflareR2.Magick/blob/main/RELEASE_NOTES.md)
