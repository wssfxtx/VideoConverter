using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Android.Content;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using VideoConverter.Models;
using VideoConverter.RemoteClient;
using VideoConverter.Services;
using AndroidNet = Android.Net;

namespace VideoConverter.AndroidApp.Services;

internal static class AndroidStoragePaths
{
    public static string GetDataDirectory(Context? context, string subDirectory)
    {
        var candidates = new[]
        {
            context?.FilesDir?.AbsolutePath,
            context?.CacheDir?.AbsolutePath,
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
        };

        foreach (string? candidate in candidates)
        {
            if (string.IsNullOrWhiteSpace(candidate)) continue;
            try
            {
                string dir = Path.Combine(candidate, subDirectory);
                Directory.CreateDirectory(dir);
                return dir;
            }
            catch
            {
                // Try the next writable Android-private directory.
            }
        }

        return Path.Combine(Path.GetTempPath(), subDirectory);
    }
}

public sealed class AndroidAppSettingsService : IAppSettingsService
{
    private readonly string _settingsPath;

    public AndroidAppSettingsService(Context? context = null)
    {
        string dir = AndroidStoragePaths.GetDataDirectory(context, "VideoConverter");
        _settingsPath = Path.Combine(dir, "settings.json");
    }

    public AppSettings LoadSettings()
    {
        try
        {
            if (File.Exists(_settingsPath))
            {
                string json = File.ReadAllText(_settingsPath);
                if (!string.IsNullOrWhiteSpace(json))
                {
                    return JsonSerializer.Deserialize(json, VideoConverterJsonContext.Default.AppSettings) ?? new AppSettings();
                }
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
            File.WriteAllText(_settingsPath, json);
        }
        catch { }
    }
}

public sealed class AndroidServerEndpointStore : IServerEndpointStore
{
    private readonly string _storePath;

    public AndroidServerEndpointStore(Context? context = null)
    {
        string dir = AndroidStoragePaths.GetDataDirectory(context, "VideoConverter");
        _storePath = Path.Combine(dir, "servers.json");
    }

    private static bool IsUsableEndpoint(ServerEndpointConfig? endpoint)
    {
        if (endpoint == null) return false;

        string url = ServerEndpointConfig.NormalizeUrl(endpoint.Url);
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri)) return false;
        return (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
               && !string.IsNullOrWhiteSpace(uri.Host);
    }

    private ServerEndpointStoreData LoadStore()
    {
        try
        {
            if (File.Exists(_storePath))
            {
                string json = File.ReadAllText(_storePath);
                if (!string.IsNullOrWhiteSpace(json))
                {
                    return JsonSerializer.Deserialize(json, VideoConverterJsonContext.Default.ServerEndpointStoreData)
                           ?? new ServerEndpointStoreData();
                }
            }
        }
        catch { }

        return new ServerEndpointStoreData();
    }

    private void SaveStore(ServerEndpointStoreData data)
    {
        try
        {
            string json = JsonSerializer.Serialize(data, VideoConverterJsonContext.Default.ServerEndpointStoreData);
            File.WriteAllText(_storePath, json);
        }
        catch { }
    }

    public IReadOnlyList<ServerEndpointConfig> LoadEndpoints()
    {
        var endpoints = LoadStore().Endpoints;
        if (endpoints == null) return Array.Empty<ServerEndpointConfig>();

        return endpoints.Where(IsUsableEndpoint)
            .Select(endpoint =>
            {
                if (string.IsNullOrWhiteSpace(endpoint.Id))
                    endpoint.Id = Guid.NewGuid().ToString("N");
                endpoint.Url = ServerEndpointConfig.NormalizeUrl(endpoint.Url);
                return endpoint;
            })
            .ToList();
    }

    public void SaveEndpoints(IReadOnlyList<ServerEndpointConfig> endpoints)
    {
        var data = LoadStore();
        data.Endpoints = endpoints?.Where(IsUsableEndpoint).ToList() ?? new List<ServerEndpointConfig>();
        SaveStore(data);
    }

    public string? GetActiveEndpointId()
        => LoadStore().ActiveEndpointId;

    public void SaveActiveEndpointId(string? id)
    {
        var data = LoadStore();
        data.ActiveEndpointId = id;
        SaveStore(data);
    }
}

public sealed class AndroidPlatformFileActions : IPlatformFileActions
{
    private readonly Context _context;
    private readonly ITranscodeBackend _backend;

    public AndroidPlatformFileActions(Context context, ITranscodeBackend backend)
    {
        _context = context;
        _backend = backend;
    }

    private static TopLevel? GetTopLevel()
    {
        if (Avalonia.Application.Current?.ApplicationLifetime is ISingleViewApplicationLifetime singleView && singleView.MainView != null)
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
            Title = "选择要上传到服务器转码的视频文件",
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
        if (string.IsNullOrWhiteSpace(url)) return;
        try
        {
            var intent = new Intent(Intent.ActionView, AndroidNet.Uri.Parse(url));
            intent.AddFlags(ActivityFlags.NewTask);
            _context.StartActivity(intent);
        }
        catch
        {
            // Opening a browser is best-effort; never block the UI on it.
        }
    }

    public Task OpenOrDownloadOutputAsync(string taskId, string outputPath)
    {
        string? url = taskId == "__logs__"
            ? _backend.GetLogsDownloadUrl()
            : _backend.GetOutputDownloadUrl(taskId);
        if (!string.IsNullOrWhiteSpace(url))
        {
            var intent = new Intent(Intent.ActionView, AndroidNet.Uri.Parse(url));
            intent.AddFlags(ActivityFlags.NewTask);
            _context.StartActivity(intent);
        }
        return Task.CompletedTask;
    }
}

public sealed class AndroidTranscodeBackend : RemoteTranscodeBackend
{
    public AndroidTranscodeBackend(string? initialBaseUrl)
        : base(initialBaseUrl, new PlatformCapabilities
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
            SupportsServerSwitch = true,
            SupportsAppUpdate = true,
            AppUpdatePlatform = AppUpdatePlatform.Android,
            PlatformLabel = "Android · Remote Server"
        })
    {
    }
}
