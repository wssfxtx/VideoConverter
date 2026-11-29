using System;
using System.IO;
using System.Text.Json;

namespace VideoConverter.Services;

public class AppSettingsService : IAppSettingsService
{
    private readonly string _settingsFilePath;

    public AppSettingsService(string? customPath = null)
    {
        if (!string.IsNullOrWhiteSpace(customPath))
        {
            _settingsFilePath = customPath;
        }
        else if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("VIDEOCONVERTER_CONFIG_DIR")))
        {
            string cfgDir = Environment.GetEnvironmentVariable("VIDEOCONVERTER_CONFIG_DIR")!;
            Directory.CreateDirectory(cfgDir);
            _settingsFilePath = Path.Combine(cfgDir, "settings.json");
        }
        else
        {
            string baseDir = AppContext.BaseDirectory;
            string localFile = Path.Combine(baseDir, "settings.json");

            try
            {
                string testFile = Path.Combine(baseDir, $".write_test_{Guid.NewGuid():N}");
                File.WriteAllText(testFile, "test");
                File.Delete(testFile);
                _settingsFilePath = localFile;
            }
            catch
            {
                string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                if (string.IsNullOrWhiteSpace(appData))
                {
                    appData = Path.GetTempPath();
                }
                string appFolder = Path.Combine(appData, "VideoConverter");
                Directory.CreateDirectory(appFolder);
                _settingsFilePath = Path.Combine(appFolder, "settings.json");
            }
        }
    }

    public AppSettings LoadSettings()
    {
        try
        {
            if (File.Exists(_settingsFilePath))
            {
                string json = File.ReadAllText(_settingsFilePath);
                var settings = JsonSerializer.Deserialize<AppSettings>(json);
                if (settings != null)
                {
                    return settings;
                }
            }
        }
        catch
        {
            // Silently fallback to default
        }

        return new AppSettings();
    }

    public void SaveSettings(AppSettings settings)
    {
        try
        {
            string? dir = Path.GetDirectoryName(_settingsFilePath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string json = JsonSerializer.Serialize(settings, new JsonSerializerOptions
            {
                WriteIndented = true
            });
            File.WriteAllText(_settingsFilePath, json);
        }
        catch
        {
            // Ignore write failures in read-only environments
        }
    }
}
