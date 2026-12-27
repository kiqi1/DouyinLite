using System.IO;
using System.Text.Json;

namespace DouyinLite;

internal sealed class AppSettings
{
    public double Width { get; set; } = 1180;
    public double Height { get; set; } = 780;
    public double? Left { get; set; }
    public double? Top { get; set; }
    public bool IsMaximized { get; set; }
    public bool LastSwipeMode { get; set; } = true;
    public bool AutoPauseOnBlur { get; set; } = true;
    public bool AutoUpdateEnabled { get; set; } = true;
    public List<string> SearchHistory { get; set; } = [];

    private static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DouyinLite", "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                var json = File.ReadAllText(SettingsPath);
                var parsed = JsonSerializer.Deserialize<AppSettings>(json);
                if (parsed != null) return parsed;
            }
        }
        catch { }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            var dir = Path.GetDirectoryName(SettingsPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var json = JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(SettingsPath, json);
        }
        catch { }
    }
}
