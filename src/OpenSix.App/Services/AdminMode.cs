using System.IO;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32;

namespace OpenSix.App.Services;

/// <summary>
/// Detects "Administrator mode": UAC is on and the process runs with a full token obtained through elevation.
/// An elevated default token (built-in Administrator, UAC set to never notify) does not count.
/// </summary>
public static class AdminMode
{
    const int TokenElevationType = 18;
    const int TokenElevationTypeDefault = 1;

    public static bool IsActive()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System");
            if (key?.GetValue("EnableLUA") is not int lua || lua == 0)
                return false;
            using var identity = WindowsIdentity.GetCurrent();
            if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
                return false;
            return GetTokenInformation(identity.Token, TokenElevationType, out int type, sizeof(int), out _) && type != TokenElevationTypeDefault;
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }

    /// <summary>
    /// Lets normal user accounts modify the game folder (grants BUILTIN\Users full control, inherited by everything
    /// inside), so OpenSix can be run without administrator rights afterwards.
    /// </summary>
    public static void GrantUsersAccess(string folder)
    {
        var directory = new DirectoryInfo(folder);
        if (!directory.Exists)
            throw new DirectoryNotFoundException("The game folder does not exist.");
        var security = directory.GetAccessControl();
        security.AddAccessRule(new FileSystemAccessRule(
            new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null),
            FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None,
            AccessControlType.Allow));
        directory.SetAccessControl(security);
    }

    [DllImport("advapi32.dll", SetLastError = true)]
    static extern bool GetTokenInformation(IntPtr token, int infoClass, out int info, int length, out int returned);
}
