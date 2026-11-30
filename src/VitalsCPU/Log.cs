namespace VitalsCPU;

/// <summary>
/// The error log from spec §10.3 — driver, sensor and write failures. Not the metrics log.
///
/// Two things matter here and both are anti-goal defence: it never throws (logging must not
/// be what takes the overlay down) and it never grows without bound. <see cref="Once"/>
/// exists because the failures this app sees are sticky — a refused temperature driver would
/// otherwise write one line per second until the disk filled.
/// </summary>
internal static class Log
{
    private const long MaxBytes = 1024 * 1024;

    private static readonly object Gate = new();
    private static readonly Dictionary<string, int> OnceCounts = new(StringComparer.Ordinal);

    internal static string Path { get; } = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "VitalsCPU",
        "vitalscpu.log");

    /// <summary>How many times a once-key has actually been written.</summary>
    internal static int Count(string key)
    {
        lock (Gate)
        {
            return OnceCounts.TryGetValue(key, out var count) ? count : 0;
        }
    }

    /// <summary>Writes the first time this key is seen and stays silent after that.</summary>
    internal static void Once(string key, string message)
    {
        lock (Gate)
        {
            if (OnceCounts.TryGetValue(key, out var count) && count > 0)
            {
                return;
            }

            OnceCounts[key] = count + 1;
        }

        Write(message);
    }

    internal static void Error(string message, Exception? exception = null) => Write(
        exception is null
            ? message
            : $"{message}: {exception.GetType().Name}: {exception.Message}");

    private static void Write(string line)
    {
        try
        {
            var directory = System.IO.Path.GetDirectoryName(Path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var file = new FileInfo(Path);
            if (file.Exists && file.Length > MaxBytes)
            {
                File.WriteAllText(Path, string.Empty);
            }

            File.AppendAllText(
                Path,
                $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}  {line}{Environment.NewLine}");
        }
        catch
        {
            // Logging is never allowed to be the failure.
        }
    }
}
