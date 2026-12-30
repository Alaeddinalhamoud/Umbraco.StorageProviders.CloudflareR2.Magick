using ImageMagick;
using ImageMagick.Formats;
using Microsoft.AspNetCore.Http;

namespace Umbraco.StorageProviders.CloudflareR2.Magick;

/// <summary>
/// The outcome of processing an image into a variant file.
/// </summary>
/// <param name="Format">The normalized output format.</param>
/// <param name="Extension">The output file extension without a dot.</param>
/// <param name="ContentType">The output MIME content type.</param>
/// <param name="Length">The output length in bytes.</param>
internal sealed record CloudflareR2ProcessedImage(string Format, string Extension, string ContentType, long Length);

/// <summary>
/// Processes images with Magick.NET using validated parameters and security limits.
/// </summary>
internal static class CloudflareR2ImageProcessor
{
    /// <summary>
    /// Validates the input signature and dimensions before decoding pixels.
    /// </summary>
    /// <param name="inputPath">The path to the downloaded original.</param>
    /// <param name="header">The first bytes of the original.</param>
    /// <param name="options">The processing options.</param>
    /// <returns>
    /// The detected normalized input format.</returns>
    public static string ValidateInput(string inputPath, ReadOnlySpan<byte> header, CloudflareR2ImageProcessingOptions options)
    {
        string? detected = CloudflareR2ImageFormats.DetectFormat(header);
        if (detected is null ||
            !options.AllowedInputFormats.Any(format => CloudflareR2ImageFormats.Normalize(format) == detected))
        {
            throw new CloudflareR2ImageProcessingException(StatusCodes.Status400BadRequest, "The media file is not an allowed image format.");
        }

        try
        {
            using var stream = new FileStream(inputPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (detected == "gif" ||
                (detected == "webp" && header.Length > 20 && header[12..16].SequenceEqual("VP8X"u8) && (header[20] & 2) != 0) ||
                (detected == "avif" && header.Length >= 12 && header[8..12].SequenceEqual("avis"u8)) ||
                (detected == "png" && IsAnimatedPng(stream)))
            {
                throw new CloudflareR2ImageProcessingException(StatusCodes.Status415UnsupportedMediaType, "Animated images are served in their original format.");
            }

            var info = new MagickImageInfo(stream, new MagickReadSettings { Format = ToMagickFormat(detected) });
            if (info.Width == 0 || info.Height == 0 || info.Width > int.MaxValue || info.Height > int.MaxValue)
            {
                throw new CloudflareR2ImageProcessingException(StatusCodes.Status400BadRequest, "The media file has invalid image dimensions.");
            }

            ulong pixels = (ulong)info.Width * info.Height;
            if (pixels > (ulong)options.MaxInputPixels)
            {
                throw new CloudflareR2ImageProcessingException(StatusCodes.Status413PayloadTooLarge, "The media file has too many pixels to process.");
            }

            string infoFormat = NormalizeMagickFormat(info.Format);
            if (!string.Equals(infoFormat, detected, StringComparison.Ordinal))
            {
                throw new CloudflareR2ImageProcessingException(StatusCodes.Status400BadRequest, "The media file content does not match its image format.");
            }
        }
        catch (CloudflareR2ImageProcessingException)
        {
            throw;
        }
        catch (Exception ex) when (ex is MagickException or IOException or ArgumentException)
        {
            throw new CloudflareR2ImageProcessingException(StatusCodes.Status400BadRequest, "The media file could not be identified as a supported image.", ex);
        }

        return detected;
    }

    /// <summary>
    /// Processes an image into a variant file.
    /// </summary>
    /// <param name="inputPath">The original image path.</param>
    /// <param name="outputPath">The output variant path.</param>
    /// <param name="inputFormat">The detected normalized input format.</param>
    /// <param name="commands">The validated request commands.</param>
    /// <param name="options">The processing options.</param>
    /// <returns>
    /// Information about the processed output.
    /// </returns>
    public static CloudflareR2ProcessedImage Process(
        string inputPath,
        string outputPath,
        string inputFormat,
        CloudflareR2ImageRequestCommands commands,
        CloudflareR2ImageProcessingOptions options)
    {
        string outputFormat = commands.Format ?? CloudflareR2ImageFormats.Normalize(options.DefaultFormat);
        if (!CloudflareR2ImageFormats.IsOutputFormat(outputFormat))
        {
            throw new CloudflareR2ImageProcessingException(StatusCodes.Status400BadRequest, "The requested image format is not supported.");
        }

        MagickFormat outputMagickFormat = ToMagickFormat(outputFormat);
        if (!IsFormatWritable(outputFormat))
        {
            throw new CloudflareR2ImageProcessingException(StatusCodes.Status400BadRequest, "The requested image format is not supported by the installed Magick.NET build.");
        }

        int quality = commands.Quality ?? options.DefaultQuality;
        MagickColor backgroundColor = ParseColor(commands.BackgroundColor ?? options.BackgroundColor);
        int? requestedWidth = commands.Width;
        int? requestedHeight = commands.Height;

        try
        {
            var readSettings = new MagickReadSettings
            {
                Format = ToMagickFormat(inputFormat),
                FrameIndex = 0,
                FrameCount = 1,
            };

            using var input = new FileStream(inputPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var image = new MagickImage(input, readSettings);

            if (image.Width == 0 || image.Height == 0 ||
                (ulong)image.Width * image.Height > (ulong)options.MaxInputPixels)
            {
                throw new CloudflareR2ImageProcessingException(StatusCodes.Status413PayloadTooLarge, "The media file has too many pixels to process.");
            }

            if (commands.AutoOrient)
            {
                image.AutoOrient();
            }

            if (commands.CropBeforeResize && commands.HasCrop)
            {
                ApplyCrop(image, commands.Crop!);
            }

            ApplyResize(image, commands, requestedWidth, requestedHeight, backgroundColor, options);

            if (!commands.CropBeforeResize && commands.HasCrop)
            {
                ApplyCrop(image, commands.Crop!);
            }

            if (image.Width > options.MaxWidth || image.Height > options.MaxHeight)
            {
                image.Resize((uint)options.MaxWidth, (uint)options.MaxHeight);
            }

            if (options.StripMetadata)
            {
                image.Strip();
            }

            image.Quality = (uint)quality;
            image.BackgroundColor = backgroundColor;

            if (outputFormat == "jpeg" && image.HasAlpha)
            {
                image.Alpha(AlphaAction.Remove);
                image.Alpha(AlphaAction.Off);
            }

            using (var output = new FileStream(outputPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                IWriteDefines? writeDefines = outputFormat switch
                {
                    "jpeg" => new JpegWriteDefines { OptimizeCoding = true },
                    "webp" => new WebPWriteDefines { Lossless = false, Method = 4 },
                    _ => null,
                };

                if (writeDefines is not null)
                {
                    image.Write(output, writeDefines);
                }
                else
                {
                    image.Write(output, outputMagickFormat);
                }
            }

            var length = new FileInfo(outputPath).Length;
            if (length == 0)
            {
                throw new CloudflareR2ImageProcessingException(StatusCodes.Status500InternalServerError, "The image processor produced an empty output.");
            }

            return new CloudflareR2ProcessedImage(
                outputFormat,
                CloudflareR2ImageFormats.GetOutputExtension(outputFormat),
                CloudflareR2ImageFormats.GetOutputContentType(outputFormat),
                length);
        }
        catch (CloudflareR2ImageProcessingException)
        {
            TryDelete(outputPath);
            throw;
        }
        catch (MagickException ex)
        {
            TryDelete(outputPath);
            throw new CloudflareR2ImageProcessingException(StatusCodes.Status400BadRequest, "The media file could not be processed as an image.", ex);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            TryDelete(outputPath);
            throw new CloudflareR2ImageProcessingException(StatusCodes.Status500InternalServerError, "The image processing operation failed.", ex);
        }
    }

    private static bool IsAnimatedPng(Stream stream)
    {
        stream.Position = 8;
        Span<byte> chunk = stackalloc byte[8];
        try
        {
            while (stream.ReadAtLeast(chunk, chunk.Length, false) == chunk.Length)
            {
                ReadOnlySpan<byte> type = chunk[4..];
                if (type.SequenceEqual("acTL"u8))
                {
                    return true;
                }

                if (type.SequenceEqual("IDAT"u8) || type.SequenceEqual("IEND"u8))
                {
                    break;
                }

                uint length = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(chunk);
                stream.Seek(length + 4L, SeekOrigin.Current);
            }

            return false;
        }
        finally
        {
            stream.Position = 0;
        }
    }

    private static void ApplyCrop(MagickImage image, float[] crop)
    {
        float left = Math.Clamp(crop[0], 0f, 1f);
        float top = Math.Clamp(crop[1], 0f, 1f);
        float right = Math.Clamp(1f - crop[2], 0f, 1f);
        float bottom = Math.Clamp(1f - crop[3], 0f, 1f);
        float minX = MathF.Min(left, right);
        float maxX = MathF.Max(left, right);
        float minY = MathF.Min(top, bottom);
        float maxY = MathF.Max(top, bottom);

        int imageWidth = (int)image.Width;
        int imageHeight = (int)image.Height;
        int x = Math.Clamp((int)MathF.Round(minX * imageWidth), 0, imageWidth - 1);
        int y = Math.Clamp((int)MathF.Round(minY * imageHeight), 0, imageHeight - 1);
        int x2 = Math.Clamp((int)MathF.Round(maxX * imageWidth), x + 1, imageWidth);
        int y2 = Math.Clamp((int)MathF.Round(maxY * imageHeight), y + 1, imageHeight);
        uint cropWidth = (uint)(x2 - x);
        uint cropHeight = (uint)(y2 - y);

        image.Crop(new MagickGeometry(x, y, cropWidth, cropHeight));
        image.ResetPage();
    }

    private static void ApplyResize(
        MagickImage image,
        CloudflareR2ImageRequestCommands commands,
        int? requestedWidth,
        int? requestedHeight,
        MagickColor backgroundColor,
        CloudflareR2ImageProcessingOptions options)
    {
        bool hasWidth = requestedWidth is > 0;
        bool hasHeight = requestedHeight is > 0;
        if (!hasWidth && !hasHeight)
        {
            return;
        }

        int sourceWidth = (int)image.Width;
        int sourceHeight = (int)image.Height;
        int targetWidth = requestedWidth ?? 0;
        int targetHeight = requestedHeight ?? 0;
        CloudflareR2ResizeMode mode = commands.ResizeMode ?? CloudflareR2ResizeMode.Crop;
        CloudflareR2Anchor anchor = commands.Anchor ?? CloudflareR2Anchor.Center;
        FilterType filter = commands.Filter ?? FilterType.Cubic;

        if (mode == CloudflareR2ResizeMode.Stretch)
        {
            int stretchWidth = hasWidth ? targetWidth : sourceWidth;
            int stretchHeight = hasHeight ? targetHeight : sourceHeight;
            if (!hasWidth || !hasHeight)
            {
                double ratio = hasWidth ? (double)targetWidth / sourceWidth : (double)targetHeight / sourceHeight;
                if (!options.AllowUpscaling && ratio > 1d)
                {
                    ratio = 1d;
                }

                stretchWidth = Math.Max(1, (int)Math.Round(sourceWidth * ratio));
                stretchHeight = Math.Max(1, (int)Math.Round(sourceHeight * ratio));
            }
            else if (!options.AllowUpscaling)
            {
                stretchWidth = Math.Min(stretchWidth, sourceWidth);
                stretchHeight = Math.Min(stretchHeight, sourceHeight);
            }

            image.Resize(new MagickGeometry((uint)stretchWidth, (uint)stretchHeight) { IgnoreAspectRatio = true }, filter);
            image.ResetPage();
            return;
        }

        double scale;
        if (hasWidth && hasHeight)
        {
            double widthScale = (double)targetWidth / sourceWidth;
            double heightScale = (double)targetHeight / sourceHeight;
            scale = mode is CloudflareR2ResizeMode.Crop or CloudflareR2ResizeMode.Min
                ? Math.Max(widthScale, heightScale)
                : Math.Min(widthScale, heightScale);
        }
        else if (hasWidth)
        {
            scale = (double)targetWidth / sourceWidth;
        }
        else
        {
            scale = (double)targetHeight / sourceHeight;
        }

        if (!options.AllowUpscaling && scale > 1d)
        {
            scale = 1d;
        }

        if (hasWidth && hasHeight && mode == CloudflareR2ResizeMode.Crop)
        {
            int cropWidth = Math.Clamp((int)Math.Round(targetWidth / scale), 1, sourceWidth);
            int cropHeight = Math.Clamp((int)Math.Round(targetHeight / scale), 1, sourceHeight);
            if (cropWidth != sourceWidth || cropHeight != sourceHeight)
            {
                if (commands.FocalPoint is { Length: 2 } focal)
                {
                    int offsetX = Math.Clamp((int)Math.Round((focal[0] * sourceWidth) - (cropWidth / 2d)), 0, sourceWidth - cropWidth);
                    int offsetY = Math.Clamp((int)Math.Round((focal[1] * sourceHeight) - (cropHeight / 2d)), 0, sourceHeight - cropHeight);
                    image.Crop(new MagickGeometry(offsetX, offsetY, (uint)cropWidth, (uint)cropHeight));
                }
                else
                {
                    image.Crop((uint)cropWidth, (uint)cropHeight, ToGravity(anchor));
                }

                image.ResetPage();
            }

            int width = Math.Clamp((int)Math.Round(cropWidth * scale), 1, targetWidth);
            int height = Math.Clamp((int)Math.Round(cropHeight * scale), 1, targetHeight);
            image.Resize(new MagickGeometry((uint)width, (uint)height) { IgnoreAspectRatio = true }, filter);
            return;
        }

        scale = Math.Min(scale, Math.Min((double)options.MaxWidth / sourceWidth, (double)options.MaxHeight / sourceHeight));
        int resizedWidth = Math.Max(1, (int)Math.Round(sourceWidth * scale));
        int resizedHeight = Math.Max(1, (int)Math.Round(sourceHeight * scale));
        if (resizedWidth != sourceWidth || resizedHeight != sourceHeight)
        {
            image.Resize((uint)resizedWidth, (uint)resizedHeight, filter);
            image.ResetPage();
        }

        if (!hasWidth || !hasHeight)
        {
            return;
        }

        if (mode is CloudflareR2ResizeMode.Pad or CloudflareR2ResizeMode.BoxPad)
        {
            if (resizedWidth >= targetWidth && resizedHeight >= targetHeight)
            {
                return;
            }

            image.BackgroundColor = backgroundColor;
            if (commands.FocalPoint is { Length: 2 } focal)
            {
                int extraX = Math.Max(0, targetWidth - resizedWidth);
                int extraY = Math.Max(0, targetHeight - resizedHeight);
                int offsetX = Math.Clamp((int)MathF.Round(extraX * focal[0]), 0, extraX);
                int offsetY = Math.Clamp((int)MathF.Round(extraY * focal[1]), 0, extraY);
                image.Extent(-offsetX, -offsetY, (uint)targetWidth, (uint)targetHeight);
            }
            else
            {
                image.Extent((uint)targetWidth, (uint)targetHeight, ToGravity(anchor), backgroundColor);
            }

            image.ResetPage();
        }
    }

    private static MagickColor ParseColor(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return new MagickColor("#FFFFFF");
        }

        try
        {
            return new MagickColor(value.Trim());
        }
        catch (Exception ex) when (ex is ArgumentException or MagickException)
        {
            throw new CloudflareR2ImageProcessingException(StatusCodes.Status400BadRequest, "The background color is invalid.", ex);
        }
    }

    private static Gravity ToGravity(CloudflareR2Anchor anchor) => anchor switch
    {
        CloudflareR2Anchor.Top => Gravity.North,
        CloudflareR2Anchor.Right => Gravity.East,
        CloudflareR2Anchor.Bottom => Gravity.South,
        CloudflareR2Anchor.Left => Gravity.West,
        CloudflareR2Anchor.TopLeft => Gravity.Northwest,
        CloudflareR2Anchor.TopRight => Gravity.Northeast,
        CloudflareR2Anchor.BottomLeft => Gravity.Southwest,
        CloudflareR2Anchor.BottomRight => Gravity.Southeast,
        _ => Gravity.Center,
    };

    internal static MagickFormat ToMagickFormat(string normalizedFormat) => normalizedFormat switch
    {
        "jpeg" => MagickFormat.Jpeg,
        "png" => MagickFormat.Png,
        "webp" => MagickFormat.WebP,
        "avif" => MagickFormat.Avif,
        "gif" => MagickFormat.Gif,
        _ => throw new CloudflareR2ImageProcessingException(StatusCodes.Status400BadRequest, "The requested image format is not supported."),
    };

    private static string NormalizeMagickFormat(MagickFormat format) => format switch
    {
        MagickFormat.Jpeg or MagickFormat.Jpg => "jpeg",
        MagickFormat.Png or MagickFormat.Png8 or MagickFormat.Png24 or MagickFormat.Png32 or MagickFormat.Png48 or MagickFormat.Png64 => "png",
        MagickFormat.WebP => "webp",
        MagickFormat.Gif or MagickFormat.Gif87 => "gif",
        MagickFormat.Avif => "avif",
        _ => format.ToString().ToLowerInvariant(),
    };

    private static bool IsFormatWritable(string normalizedFormat)
    {
        IMagickFormatInfo? info = MagickFormatInfo.Create(ToMagickFormat(normalizedFormat));
        return info is not null && info.SupportsWriting;
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
            // Best-effort cleanup.
        }
        catch (UnauthorizedAccessException)
        {
            // Best-effort cleanup.
        }
    }
}




