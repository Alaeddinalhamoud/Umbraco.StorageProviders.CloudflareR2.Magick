# Magick.NET image processing for Umbraco on Cloudflare R2

`StorageProviders.Umbraco.CloudflareR2.Magick` adds on-demand resizing, cropping and format conversion to the Cloudflare R2 media provider. Magick.NET processes the original image and can store the generated variants in the same R2 bucket.

| Umbraco CMS | Application target framework |
| --- | --- |
| 17 or 18 | `net10.0` |
| 19 | `net11.0` |

Use the latest patch release available for your Umbraco version. Follow the [Cloudflare R2 storage provider setup](https://github.com/Alaeddinalhamoud/Umbraco.StorageProviders.CloudflareR2#readme) to configure the bucket, credentials and media delivery mode.

## Cost comparison with Azure Blob Storage

Cloudflare R2 is typically cheaper than an Azure Storage account for Umbraco media because R2 has no egress charges and includes monthly free storage and operations. The table compares pay-as-you-go USD list prices for Cloudflare R2 Standard storage with Azure Blob Storage Hot tier, locally redundant storage (LRS), in East US, checked in December 2026.

| Item | Cloudflare R2 | Azure Blob Storage (Hot, LRS, East US) |
| --- | --- | --- |
| Storage | $0.015/GB-month for existing pay-as-you-go subscriptions until March 15, 2027; $0.0185/GB-month for new subscriptions from January 1, 2027, and for existing subscriptions from March 15, 2027 | $0.0208/GB-month (first 50 TB) |
| Uploads / writes | Class A: $4.50 per million requests after 1 million free per month | Write operations: $5.00 per million ($0.05 per 10,000) |
| Downloads / reads | Class B: $0.36 per million requests after 10 million free per month | Read operations: $0.40 per million ($0.004 per 10,000) |
| Internet egress | Free | First 100 GB/month free, then from $0.08/GB with Internet routing ($0.087/GB with default Microsoft routing) |
| Monthly free tier | 10 GB-month storage, 1 million Class A requests and 10 million Class B requests | No ongoing free allowance comparable to R2's monthly tiers |

At the $0.015/GB-month R2 rate, R2 storage is about 28% cheaper than Azure Hot LRS; at the $0.0185/GB-month rate it is about 11% cheaper. R2 write and read operations are each about 10% cheaper per million requests, before R2's free monthly allowances. Egress is the largest difference: the first 100 GB/month is free on Azure and data transfer out is then charged, while direct R2 egress is free.

For example, a site that stores 100 GB, uploads 500,000 files, serves 10 million downloads and transfers 500 GB to the internet in one month would pay:

| Monthly usage | Cloudflare R2 at $0.015/GB-month | Cloudflare R2 at $0.0185/GB-month (from 2027) | Azure Blob Hot LRS, East US |
| --- | --- | --- | --- |
| 100 GB storage | $1.35 (90 billable GB after 10 GB free) | $1.67 (90 billable GB after 10 GB free) | $2.08 |
| 500,000 uploads | $0.00 (within 1 million free Class A requests) | $0.00 (within 1 million free Class A requests) | $2.50 |
| 10 million downloads | $0.00 (within 10 million free Class B requests) | $0.00 (within 10 million free Class B requests) | $4.00 |
| 500 GB internet egress | $0.00 | $0.00 | $32.00 (400 GB after 100 GB free) |
| **Total** | **$1.35** | **$1.67** | **$40.58** |

That month costs about $39.23 (97%) less on R2 at the current storage rate, or $38.91 (96%) less at the 2027 rate. The 500,000 uploads and 10 million downloads are free within R2's monthly allowances, while the same requests add $6.50 per month on Azure on their own.

Azure prices vary by region, redundancy, access tier and agreement, and Cloudflare rounds billable usage up to the next billing unit. Direct R2 egress is free; if you use `ApplicationProxied` delivery, your application host's bandwidth charges still apply. See [Cloudflare R2 pricing](https://developers.cloudflare.com/r2/pricing/), [Azure Blob Storage pricing](https://azure.microsoft.com/en-us/pricing/details/storage/blobs/) and [Azure bandwidth pricing](https://azure.microsoft.com/en-us/pricing/details/bandwidth/).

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
