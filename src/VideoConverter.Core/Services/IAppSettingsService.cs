using System.Collections.Generic;
using VideoConverter.Models;

namespace VideoConverter.Services;

public class AppSettings
{
    public string Theme { get; set; } = "Light";
    public bool SaveToSourceDirectory { get; set; } = true;
    public bool DeleteSourceAfterConversion { get; set; } = false;
    public string OutputDirectory { get; set; } = string.Empty;
    public string OutputSuffix { get; set; } = "_converted";
    public bool MergeVideos { get; set; }
    public int MaxConcurrentTasks { get; set; } = 1;
    public List<SambaServerConfig> SambaServers { get; set; } = new();
}

public interface IAppSettingsService
{
    AppSettings LoadSettings();
    void SaveSettings(AppSettings settings);
}
