using ImageMagick;
using ImageMagick.Configuration;

namespace Umbraco.StorageProviders.CloudflareR2.Magick;

/// <summary>
/// Initializes Magick.NET once per process with a restrictive policy, no external delegates and resource limits.
/// </summary>
internal static class CloudflareR2MagickRuntime
{
    private static readonly object Sync = new();
    private static volatile bool _initialized;

    /// <summary>
    /// Ensures Magick.NET is initialized and applies the configured resource limits.
    /// </summary>
    /// <param name="options">The image processing options.</param>
    public static void EnsureInitialized(CloudflareR2ImageProcessingOptions options)
    {
        if (!_initialized)
        {
            lock (Sync)
            {
                if (!_initialized)
                {
                    InitializeCore(options);
                    ConfigureLimits(options);
                    _initialized = true;
                }
            }
        }
    }

    private static void InitializeCore(CloudflareR2ImageProcessingOptions options)
    {
        var tempDirectory = string.IsNullOrWhiteSpace(options.TempDirectory)
            ? Path.Combine(Path.GetTempPath(), "umbraco-cloudflare-r2")
            : options.TempDirectory;
        Directory.CreateDirectory(tempDirectory);
        MagickNET.SetTempDirectory(tempDirectory);

        IConfigurationFiles configuration = ConfigurationFiles.Default;
        configuration.Delegates.Data = "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<delegatemap />";
        configuration.Policy.Data = AppendSecurityPolicy(configuration.Policy.Data);
        MagickNET.Initialize(configuration);
    }

    private static string AppendSecurityPolicy(string policy)
    {
        const string securityRules = """
  <policy domain="delegate" rights="none" pattern="*" />
  <policy domain="coder" rights="none" pattern="URL" />
  <policy domain="coder" rights="none" pattern="HTTP" />
  <policy domain="coder" rights="none" pattern="HTTPS" />
  <policy domain="coder" rights="none" pattern="FTP" />
  <policy domain="coder" rights="none" pattern="MVG" />
  <policy domain="coder" rights="none" pattern="MSL" />
  <policy domain="coder" rights="none" pattern="TEXT" />
  <policy domain="coder" rights="none" pattern="LABEL" />
  <policy domain="coder" rights="none" pattern="CAPTION" />
  <policy domain="coder" rights="none" pattern="EPHEMERAL" />
  <policy domain="coder" rights="none" pattern="SVG" />
  <policy domain="coder" rights="none" pattern="MSVG" />
  <policy domain="coder" rights="none" pattern="RSVG" />
  <policy domain="coder" rights="none" pattern="PS" />
  <policy domain="coder" rights="none" pattern="PDF" />
  <policy domain="coder" rights="none" pattern="EPS" />
  <policy domain="coder" rights="none" pattern="XPS" />
  <policy domain="coder" rights="none" pattern="VID" />
  <policy domain="module" rights="none" pattern="{MSL,MVG,URL,HTTP,HTTPS,FTP,PLT,VID,WPG}" />
""";
        int index = policy.LastIndexOf("</policymap>", StringComparison.OrdinalIgnoreCase);
        if (index < 0)
        {
            return policy + "\n<policymap>\n" + securityRules + "</policymap>\n";
        }

        return policy.Insert(index, securityRules);
    }

    private static void ConfigureLimits(CloudflareR2ImageProcessingOptions options)
    {
        lock (Sync)
        {
            ResourceLimits.Memory = (ulong)options.MemoryLimitMB * 1024 * 1024;
            ResourceLimits.Area = (ulong)options.MaxInputPixels;
            ResourceLimits.Width = 32768;
            ResourceLimits.Height = 32768;
            ResourceLimits.Time = (ulong)options.TimeoutSeconds;
            ResourceLimits.Thread = (ulong)Math.Clamp(Environment.ProcessorCount, 1, 4);
            ResourceLimits.ListLength = 16;
            ResourceLimits.MaxProfileSize = 64UL * 1024 * 1024;
            ResourceLimits.Disk = 1024UL * 1024 * 1024;
        }
    }
}


