using System.Security.Principal;

namespace WinForge.Platform.Windows.Security;

/// <summary>
/// Canonical process elevation probe shared across Windows platform providers.
/// </summary>
internal static class WindowsPrivilegeProbe
{
    internal static bool IsCurrentProcessAdministrator()
    {
        try
        {
            using WindowsIdentity identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }
}
