using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;

namespace OpenSix.App.Services;

internal static class ReleaseUpdates
{
    static readonly HttpClient Client = new()
    {
        Timeout = TimeSpan.FromSeconds(10),
        MaxResponseContentBufferSize = 64 * 1024,
    };
    static readonly HttpClient InstallerClient = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = System.Threading.Timeout.InfiniteTimeSpan,
    };

    static readonly Assembly AppAssembly = typeof(App).Assembly;
    internal static Version CurrentVersion { get; } = AppAssembly.GetName().Version ?? new Version(1, 0, 0, 0);
    internal static string? FeedAddress { get; } = ReadMetadata("OpenSixUpdateFeed");
    static string? UpdatePublicKey { get; } = ReadMetadata("OpenSixUpdatePublicKey");
    /// <summary>The setup leaves its uninstaller beside the app. A copy from the zip has none and is not updated in place.</summary>
    internal static bool IsInstalled { get; } = File.Exists(Path.Combine(AppContext.BaseDirectory, "unins000.exe"));
    internal static bool HasSignedFeed => TryHttpsUri(FeedAddress, out _) && !string.IsNullOrWhiteSpace(UpdatePublicKey);
    internal static bool CanInstall => IsInstalled && HasSignedFeed;
    static string StagingFolder => Path.Combine(AppSettings.SettingsDirectory, "UpdateStaging");

    internal sealed record Release(Version Version, Uri Page, ReleaseInstaller.Installer? Installer);

    static string? ReadMetadata(string key) => AppAssembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .FirstOrDefault(attribute => attribute.Key == key)?.Value;

    internal static async Task<Release> CheckAsync()
    {
        if (!TryHttpsUri(FeedAddress, out var feed))
            throw new InvalidDataException("This build has no release feed.");
        ReleaseInstaller.DeleteOldSetups(StagingFolder);
        var manifest = await Client.GetStringAsync(feed).ConfigureAwait(false);
        return Parse(manifest);
    }

    internal static Release Parse(string manifest)
    {
        using var json = JsonDocument.Parse(manifest);
        var root = json.RootElement;
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("version", out var number) || number.ValueKind != JsonValueKind.String ||
            !Version.TryParse(number.GetString(), out var version) ||
            !root.TryGetProperty("releaseUrl", out var url) || url.ValueKind != JsonValueKind.String ||
            !TryHttpsUri(url.GetString(), out var page))
            throw new InvalidDataException("The release feed needs a version and an HTTPS release page.");
        var fullVersion = new Version(version.Major, version.Minor, Math.Max(version.Build, 0), Math.Max(version.Revision, 0));
        if (!root.TryGetProperty("installer", out var installer) || installer.ValueKind == JsonValueKind.Null)
            return new Release(fullVersion, page, null);
        if (installer.ValueKind != JsonValueKind.Object ||
            !installer.TryGetProperty("url", out var installerUrl) || installerUrl.ValueKind != JsonValueKind.String ||
            !TryHttpsUri(installerUrl.GetString(), out var address) ||
            !installer.TryGetProperty("size", out var installerSize) || installerSize.ValueKind != JsonValueKind.Number ||
            !installerSize.TryGetInt64(out long size) ||
            !installer.TryGetProperty("sha256", out var installerHash) || installerHash.ValueKind != JsonValueKind.String ||
            !installer.TryGetProperty("signature", out var installerSignature) || installerSignature.ValueKind != JsonValueKind.String)
            throw new InvalidDataException("The release installer needs an HTTPS URL, size, SHA-256 hash, and signature.");
        return new Release(fullVersion, page, new ReleaseInstaller.Installer(address, size, installerHash.GetString()!,
            installerSignature.GetString()!));
    }

    internal static Task<string> PrepareInstallerAsync(Release release, CancellationToken cancellationToken)
    {
        if (!CanInstall || release.Installer == null)
            throw new InvalidOperationException("The release installer or public key is unavailable.");
        return ReleaseInstaller.PrepareAsync(InstallerClient, release.Installer, release.Version, UpdatePublicKey!,
            StagingFolder, cancellationToken);
    }

    static bool TryHttpsUri(string? text, out Uri uri)
    {
        if (Uri.TryCreate(text, UriKind.Absolute, out var candidate) && candidate.Scheme == Uri.UriSchemeHttps &&
            candidate.UserInfo.Length == 0)
        {
            uri = candidate;
            return true;
        }
        uri = null!;
        return false;
    }
}
