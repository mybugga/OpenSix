using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;

namespace OpenSix.App.Services;

/// <summary>The project's web pages behind the Help menu and the application error window.</summary>
internal enum ProjectLink
{
    Website,
    Feedback,
    BugReport,
    Community,
    Discussion,
    Support,
}

/// <summary>
/// Reads the project's web addresses from the build. Each one is a <c>OpenSix&lt;name&gt;Url</c> build property, empty by
/// default, which OpenSix.App.csproj stores as assembly metadata. Commands and links whose address is empty stay hidden.
/// </summary>
internal static class ProjectLinks
{
    static readonly Dictionary<ProjectLink, Uri?> Addresses = Enum.GetValues<ProjectLink>()
        .ToDictionary(link => link, link => Parse(Read(MetadataKey(link))));

    internal static string MetadataKey(ProjectLink link) => $"OpenSix{link}Url";

    /// <summary>The address of <paramref name="link"/>, or null when the build has none.</summary>
    internal static Uri? Address(ProjectLink link) => Addresses[link];

    internal static bool IsAvailable(ProjectLink link) => Addresses[link] != null;

    /// <summary>Opens the link in the default browser; returns an error message when Windows cannot.</summary>
    internal static string? Open(ProjectLink link)
    {
        if (Addresses[link] is not { } address)
            return null;
        try
        {
            Process.Start(new ProcessStartInfo(address.AbsoluteUri) { UseShellExecute = true });
            return null;
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException)
        {
            return error.Message;
        }
    }

    /// <summary>Only absolute web addresses are opened, so a mistyped value never starts a program.</summary>
    internal static Uri? Parse(string? value) =>
        Uri.TryCreate(value?.Trim(), UriKind.Absolute, out var address) &&
        (address.Scheme == Uri.UriSchemeHttps || address.Scheme == Uri.UriSchemeHttp) ? address : null;

    static string? Read(string key) => typeof(ProjectLinks).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .FirstOrDefault(attribute => attribute.Key == key)?.Value;
}

/// <summary>Starts the Windows Steps Recorder (psr.exe), OpenIV's "Record steps to reproduce a problem".</summary>
internal static class StepsRecorder
{
    /// <summary>Returns an error message when the recorder could not be started.</summary>
    internal static string? Start()
    {
        try
        {
            Process.Start(new ProcessStartInfo("psr.exe") { UseShellExecute = true });
            return null;
        }
        catch (Win32Exception error)
        {
            return $"Steps Recorder could not be started. {error.Message}";
        }
    }
}
