using System.Text.Json;

namespace VitalsCPU;

public sealed record Offset
{
    public int X { get; init; } = 16;
    public int Y { get; init; } = 16;
}

public sealed record Modules
{
    public bool Cpu { get; init; } = true;
    public bool Memory { get; init; } = true;
    public bool Temperature { get; init; } = true;
}

public sealed record Thresholds
{
    public double Cpu { get; init; } = 85;
    public double Memory { get; init; } = 85;
    public double Temperature { get; init; } = 80;
}

public sealed record LoggingOptions
{
    public bool Enabled { get; init; } = true;
    public int RollupSeconds { get; init; } = 15;
    public int RetentionDays { get; init; } = 30;
}

public sealed record Config
{
    public string Layout { get; init; } = "card";
    public string Scale { get; init; } = "normal";
    public double Opacity { get; init; } = 0.85;
    public int Monitor { get; init; }
    public string Corner { get; init; } = "topRight";
    public Offset Offset { get; init; } = new();
    public int SampleIntervalMs { get; init; } = 1000;
    public int TopCount { get; init; } = 3;
    public bool GroupByName { get; init; } = true;
    public double SmoothingAlpha { get; init; } = 0.3;

    /// <summary>
    /// When true the widget is invisible to the mouse except its buttons, and moving it
    /// needs the top band or Alt. When false — the default — a plain click-drag moves it
    /// from anywhere, at the cost of clicks no longer reaching what is underneath. The two
    /// cannot both be true: Windows decides whether a pixel is solid before the click is
    /// delivered, so there is no "pass it through after the fact".
    /// </summary>
    public bool ClickThrough { get; init; }
    public Modules Modules { get; init; } = new();
    public Thresholds Thresholds { get; init; } = new();
    public LoggingOptions Logging { get; init; } = new();
    public bool StartWithWindows { get; init; }
}

public static class ConfigStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };

    private static readonly string[] Layouts = ["card", "strip"];

    private static readonly string[] Scales = ["compact", "normal", "large"];

    private static readonly string[] Corners =
        ["topLeft", "topRight", "bottomLeft", "bottomRight", "top"];

    public static string Path { get; } = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "VitalsCPU",
        "config.json");

    /// <summary>Reads the config, writing the defaults file the first time there is none.</summary>
    public static Config Load()
    {
        if (!File.Exists(Path))
        {
            Save(new Config());
        }

        return LoadFrom(Path);
    }

    public static void Save(Config config) => SaveTo(Path, config);

    /// <summary>
    /// Never throws and never returns null. The app is launched at login, where a crash on a
    /// hand-edited config would leave nothing on screen to explain itself — so an unreadable
    /// file means defaults, not an error.
    /// </summary>
    public static Config LoadFrom(string path)
    {
        try
        {
            var parsed = JsonSerializer.Deserialize<Config>(File.ReadAllText(path), Options);
            return Normalize(parsed ?? new Config());
        }
        catch
        {
            return new Config();
        }
    }

    public static void SaveTo(string path, Config config)
    {
        try
        {
            var directory = System.IO.Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllText(path, JsonSerializer.Serialize(config, Options));
        }
        catch
        {
            // An unwritable config costs the setting, not the session.
        }
    }

    /// <summary>
    /// Clamps every numeric field into a range the app can actually run at and replaces an
    /// unrecognised layout or corner with its default. Hand-editing the file is a supported
    /// way to configure this app, so a typo has to land somewhere sane.
    /// </summary>
    public static Config Normalize(Config raw) => raw with
    {
        Layout = Pick(raw.Layout, Layouts, "card"),
        Scale = Pick(raw.Scale, Scales, "normal"),
        Corner = Pick(raw.Corner, Corners, "topRight"),
        Opacity = Math.Clamp(raw.Opacity, 0.1, 1.0),
        SampleIntervalMs = Math.Clamp(raw.SampleIntervalMs, 250, 5000),
        TopCount = Math.Clamp(raw.TopCount, 1, 10),
        SmoothingAlpha = Math.Clamp(raw.SmoothingAlpha, 0.05, 1.0),
        Logging = raw.Logging with
        {
            RollupSeconds = Math.Clamp(raw.Logging.RollupSeconds, 5, 300),
            RetentionDays = Math.Clamp(raw.Logging.RetentionDays, 1, 365),
        },
    };

    /// <summary>
    /// How much to scale the whole overlay. One factor over the entire layout, so neither
    /// the card nor the strip needs a second design. Anything unrecognised renders at 1x —
    /// a typo in the config must never produce a zero-sized window.
    /// </summary>
    public static double ScaleFactor(string scale) => Pick(scale, Scales, "normal") switch
    {
        "compact" => 0.85,
        "large" => 1.25,
        _ => 1.0,
    };

    /// <summary>Matches case-insensitively but returns the canonical spelling.</summary>
    private static string Pick(string value, string[] allowed, string fallback)
    {
        foreach (var candidate in allowed)
        {
            if (string.Equals(candidate, value, StringComparison.OrdinalIgnoreCase))
            {
                return candidate;
            }
        }

        return fallback;
    }
}
