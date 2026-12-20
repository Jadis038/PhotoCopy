using System.Globalization;
using System.Text.Json;
using LensOffload.Core.Models;

namespace LensOffload.Core.Services;

public class SettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    public string SettingsDirectory { get; }
    public string SettingsFilePath { get; }

    public SettingsService(string? customSettingsDir = null)
    {
        SettingsDirectory = customSettingsDir ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "LensOffload");
        SettingsFilePath = Path.Combine(SettingsDirectory, "settings.json");
    }

    public AppSettings Load()
    {
        try
        {
            if (File.Exists(SettingsFilePath))
            {
                var json = File.ReadAllText(SettingsFilePath);
                var settings = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                if (settings != null)
                {
                    if (string.IsNullOrWhiteSpace(settings.BaseOutputDirectory))
                    {
                        settings.BaseOutputDirectory =
                            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                    }
                    settings.CustomCameraAliases ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    return settings;
                }
            }
        }
        catch
        {
            // Fall back to defaults on corrupted config
        }

        return new AppSettings();
    }

    public void Save(AppSettings settings)
    {
        Directory.CreateDirectory(SettingsDirectory);
        var json = JsonSerializer.Serialize(settings, JsonOptions);
        File.WriteAllText(SettingsFilePath, json);
    }

    /// <summary>
    /// Formats the event root folder name: e.g. "2026年1月1日活动" (no leading zeros for month/day).
    /// </summary>
    public static string FormatEventFolderName(DateTime date, string suffix = "活动")
    {
        var cleanSuffix = string.IsNullOrWhiteSpace(suffix) ? "活动" : suffix.Trim();
        return $"{date.ToString("yyyy年M月d日", CultureInfo.InvariantCulture)}{cleanSuffix}";
    }

    public static string GetEventOutputDirectory(AppSettings settings, DateTime? targetDate = null)
    {
        var date = (targetDate ?? DateTime.Today).Date;
        var baseDir = string.IsNullOrWhiteSpace(settings.BaseOutputDirectory)
            ? Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)
            : settings.BaseOutputDirectory;
        return Path.Combine(baseDir, FormatEventFolderName(date, settings.EventFolderSuffix));
    }
}
