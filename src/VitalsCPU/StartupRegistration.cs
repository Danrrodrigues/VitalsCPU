using Microsoft.Win32;

namespace VitalsCPU;

/// <summary>
/// "Start with Windows", via the per-user Run key. Not a scheduled task and not a service:
/// both would want administrator, and the spec forbids this app ever asking for it.
/// </summary>
internal static class StartupRegistration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "VitalsCPU";

    internal static void Set(bool enabled, string exePath)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey, writable: true);

            if (enabled)
            {
                key.SetValue(ValueName, $"\"{exePath}\"");
            }
            else
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
            }
        }
        catch (Exception ex)
        {
            Log.Error("could not update the start-with-Windows setting", ex);
        }
    }

    internal static bool IsEnabled(string exePath)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            var value = key?.GetValue(ValueName) as string;

            return value is not null
                   && value.Trim('"').Equals(exePath, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex)
        {
            Log.Error("could not read the start-with-Windows setting", ex);
            return false;
        }
    }
}
