namespace VitalsCPU;

/// <summary>
/// A shortcut in the per-user Start menu, which is the only thing that makes a portable exe
/// findable by typing its name. Per-user on purpose: the machine-wide folder needs
/// administrator, and the spec forbids this app ever asking for it.
///
/// The .lnk is written through WScript.Shell rather than by hand. A shortcut is a structured
/// binary with a link-target ID list in it, and the shell is the only thing that gets that
/// format right across Windows versions — late-bound COM here is a hundred lines of
/// IShellLink plumbing not written.
/// </summary>
internal static class StartMenuShortcut
{
    internal static string Path { get; } = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.Programs), "VitalsCPU.lnk");

    internal static bool IsPresent()
    {
        try
        {
            return File.Exists(Path);
        }
        catch (Exception ex)
        {
            Log.Error("could not read the Start menu shortcut", ex);
            return false;
        }
    }

    /// <summary>
    /// Creates or removes the shortcut. <paramref name="path"/> exists so the selfcheck can
    /// exercise the COM write against a temp file instead of the user's real Start menu.
    /// </summary>
    internal static void Set(bool wanted, string exePath, string? path = null)
    {
        path ??= Path;

        try
        {
            if (!wanted)
            {
                File.Delete(path);
                return;
            }

            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType is null)
            {
                Log.Error("could not create the Start menu shortcut", new Exception("WScript.Shell is not registered"));
                return;
            }

            dynamic shell = Activator.CreateInstance(shellType)!;
            dynamic link = shell.CreateShortcut(path);
            link.TargetPath = exePath;
            link.WorkingDirectory = System.IO.Path.GetDirectoryName(exePath) ?? string.Empty;
            link.Description = "CPU, memory and temperature overlay";
            link.Save();
        }
        catch (Exception ex)
        {
            Log.Error("could not update the Start menu shortcut", ex);
        }
    }
}
