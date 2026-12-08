using System;
using System.Collections.Generic;
using System.Runtime.Versioning;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using VideoConverter.Models;
using VideoConverter.RemoteClient;
using VideoConverter.Services;

namespace VideoConverter.Web.Client.Services;

[SupportedOSPlatform("browser")]
public sealed class WebAppSettingsService : IAppSettingsService
{
    private const string StorageKey = "videoconverter_settings_v1";

    public AppSettings LoadSettings()
    {
        try
        {
            string? json = BrowserInterop.GetStorageItem(StorageKey);
            if (!string.IsNullOrWhiteSpace(json))
            {
                return JsonSerializer.Deserialize(json, VideoConverterJsonContext.Default.AppSettings) ?? new AppSettings();
            }
        }
        catch { }

        return new AppSettings();
    }

    public void SaveSettings(AppSettings settings)
    {
        try
        {
            string json = JsonSerializer.Serialize(settings, VideoConverterJsonContext.Default.AppSettings);
            BrowserInterop.SetStorageItem(StorageKey, json);
        }
        catch { }
    }
}

[SupportedOSPlatform("browser")]
public sealed class WebPlatformFileActions : IPlatformFileActions
{
    private readonly ITranscodeBackend _backend;

    public WebPlatformFileActions(ITranscodeBackend backend)
    {
        _backend = backend;
    }

    private static TopLevel? GetTopLevel()
    {
        if (Application.Current?.ApplicationLifetime is ISingleViewApplicationLifetime singleView && singleView.MainView != null)
        {
            return TopLevel.GetTopLevel(singleView.MainView);
        }
        return null;
    }

    public async Task<IReadOnlyList<PickedInputFile>> PickVideoFilesAsync()
    {
        var topLevel = GetTopLevel();
        if (topLevel == null) return Array.Empty<PickedInputFile>();

        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "选择要上传到服务端转码的视频文件",
            AllowMultiple = true,
            FileTypeFilter = new[]
            {
                new FilePickerFileType("视频文件")
                {
                    Patterns = new[] { "*.mp4", "*.mkv", "*.avi", "*.mov", "*.wmv", "*.flv", "*.webm", "*.ts", "*.m4v" }
                },
                new FilePickerFileType("所有文件") { Patterns = new[] { "*.*" } }
            }
        });

        if (files == null || files.Count == 0) return Array.Empty<PickedInputFile>();

        var list = new List<PickedInputFile>();
        foreach (var file in files)
        {
            var captured = file;
            var props = await captured.GetBasicPropertiesAsync();
            list.Add(new PickedInputFile
            {
                FileName = captured.Name,
                SizeBytes = (long)(props.Size ?? 0),
                OpenReadAsync = async _ => await captured.OpenReadAsync()
            });
        }
        return list;
    }

    public Task<IReadOnlyList<string>> PickLocalFoldersAsync() =>
        Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());

    public Task<string?> PickOutputDirectoryAsync() =>
        Task.FromResult<string?>(null);

    public Task<string?> PickFFmpegExecutableAsync() =>
        Task.FromResult<string?>(null);

    public void OpenUrl(string url)
    {
        if (!string.IsNullOrWhiteSpace(url))
        {
            BrowserInterop.TriggerDownload(url);
        }
    }

    public Task OpenOrDownloadOutputAsync(string taskId, string outputPath)
    {
        string? url = taskId == "__logs__"
            ? _backend.GetLogsDownloadUrl()
            : _backend.GetOutputDownloadUrl(taskId);
        if (!string.IsNullOrWhiteSpace(url))
        {
            BrowserInterop.TriggerDownload(url);
        }
        return Task.CompletedTask;
    }
}

[SupportedOSPlatform("browser")]
public sealed class WebTranscodeBackend : RemoteTranscodeBackend
{
    public WebTranscodeBackend(string baseUrl)
        : base(baseUrl, new PlatformCapabilities
        {
            SupportsLocalFilePaths = false,
            SupportsFolderPicker = false,
            SupportsLocalFolderOpen = false,
            SupportsCustomFFmpegPicker = false,
            SupportsBrowserUpload = true,
            SupportsServerDirectoryBrowser = true,
            SupportsDownloadOutput = true,
            SupportsWindowChrome = false,
            SupportsSamba = true,
            SupportsServerSwitch = false,
            PlatformLabel = "Web WASM · Linux Docker"
        })
    {
    }
}
