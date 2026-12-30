# Release notes

## 1.0.1

- Adds a NuGet package icon representing Umbraco, Cloudflare R2, image processing, and Magick.NET.

## 1.0.0

Initial release of `StorageProviders.Umbraco.CloudflareR2.Magick` by Alaeddin Alhamoud.

- Supports Umbraco CMS 17 and 18 on .NET 10 and Umbraco CMS 19 on .NET 11 in a single NuGet package.
- Adds on-demand resizing, cropping, focal-point handling and format conversion using Magick.NET. WebP is the default output.
- Integrates with Umbraco's crop URL generation, image dimension extraction and signed image requests.
- Stores generated variants in Cloudflare R2, with application-proxied delivery or redirects to a public R2 origin for cached variants.
- Invalidates persisted variants when source media changes through the storage provider. Includes configurable processing limits and an appsettings JSON schema.

See the [README](https://github.com/Alaeddinalhamoud/Umbraco.StorageProviders.CloudflareR2.Magick#readme) for installation, registration and cache configuration.
