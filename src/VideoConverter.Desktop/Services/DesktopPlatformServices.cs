using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using VideoConverter.Models;
using VideoConverter.Services;

namespace VideoConverter.Desktop.Services;

public sealed class DesktopServerEndpointStore : IServerEndpointStore
{
    private readonly string _storePath;

    public DesktopServerEndpointStore()
    {
        string dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "VideoConverter");
        Directory.CreateDirectory(dir);
        _storePath = Path.Combine(dir, "desktop_servers.json");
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

    public IReadOnlyList<ServerEndpointConfig> LoadEndpoints() => LoadStore().Endpoints;

    public void SaveEndpoints(IReadOnlyList<ServerEndpointConfig> endpoints)
    {
        var data = LoadStore();
        data.Endpoints = endpoints.ToList();
        SaveStore(data);
    }

    public string? GetActiveEndpointId() => LoadStore().ActiveEndpointId;

    public void SaveActiveEndpointId(string? id)
    {
        var data = LoadStore();
        data.ActiveEndpointId = id;
        SaveStore(data);
    }
}

public sealed class DesktopPlatformFileActions : IPlatformFileActions
{
    private readonly Func<Window?> _windowAccessor;
    private readonly Func<ITranscodeBackend?>? _backendAccessor;
    private readonly Func<bool>? _isRemoteAccessor;

    public DesktopPlatformFileActions(
        Func<Window?> windowAccessor,
        Func<ITranscodeBackend?>? backendAccessor = null,
        Func<bool>? isRemoteAccessor = null)
    {
        _windowAccessor = windowAccessor;
        _backendAccessor = backendAccessor;
        _isRemoteAccessor = isRemoteAccessor;
    }

    public async Task<IReadOnlyList<PickedInputFile>> PickVideoFilesAsync()
    {
        var win = _windowAccessor();
        if (win == null) return Array.Empty<PickedInputFile>();

        var files = await win.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "选择要转换的视频文件",
            AllowMultiple = true,
            FileTypeFilter = new[]
            {
                new FilePickerFileType("所有支持的视频文件")
                {
                    Patterns = new[] { "*.mp4", "*.mkv", "*.avi", "*.mov", "*.wmv", "*.flv", "*.webm", "*.ts", "*.m4v" }
                },
                new FilePickerFileType("所有文件") { Patterns = new[] { "*.*" } }
            }
        });

        if (files == null || files.Count == 0) return Array.Empty<PickedInputFile>();

        return files
            .Select(f =>
            {
                string localPath = f.Path.LocalPath;
                long size = 0;
                try { if (File.Exists(localPath)) size = new FileInfo(localPath).Length; } catch { }
                return new PickedInputFile
                {
                    FileName = f.Name,
                    LocalPath = localPath,
                    SizeBytes = size,
                    OpenReadAsync = async _ => await f.OpenReadAsync()
                };
            })
            .Where(x => !string.IsNullOrEmpty(x.LocalPath))
            .ToList();
    }

    public async Task<IReadOnlyList<string>> PickLocalFoldersAsync()
    {
        var win = _windowAccessor();
        if (win == null) return Array.Empty<string>();

        var folders = await win.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "选择包含视频的文件夹 (将自动递归扫描子文件夹)",
            AllowMultiple = true
        });

        if (folders == null || folders.Count == 0) return Array.Empty<string>();

        return folders.Select(f => f.Path.LocalPath).Where(p => !string.IsNullOrEmpty(p)).ToList();
    }

    public async Task<string?> PickOutputDirectoryAsync()
    {
        var win = _windowAccessor();
        if (win == null) return null;

        var folders = await win.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "选择转码输出目录 (留空则默认保存在源视频同目录)"
        });

        return folders != null && folders.Count > 0 ? folders[0].Path.LocalPath : null;
    }

    public async Task<string?> PickFFmpegExecutableAsync()
    {
        var win = _windowAccessor();
        if (win == null) return null;

        var files = await win.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "选择 FFmpeg 可执行文件路径",
            AllowMultiple = false,
            FileTypeFilter = new[]
            {
                new FilePickerFileType("FFmpeg 可执行文件") { Patterns = new[] { "ffmpeg.exe", "ffmpeg" } },
                new FilePickerFileType("所有文件") { Patterns = new[] { "*.*" } }
            }
        });

        return files != null && files.Count > 0 ? files[0].Path.LocalPath : null;
    }

    public void OpenUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch
        {
            // Opening a browser is best-effort; never block the UI on it.
        }
    }

    public Task OpenOrDownloadOutputAsync(string taskId, string outputPath)
    {
        try
        {
            if (_isRemoteAccessor?.Invoke() == true && _backendAccessor?.Invoke() is { } backend)
            {
                string? url = taskId == "__logs__"
                    ? backend.GetLogsDownloadUrl()
                    : backend.GetOutputDownloadUrl(taskId);
                if (!string.IsNullOrWhiteSpace(url))
                {
                    Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
                }
                return Task.CompletedTask;
            }

            if (OperatingSystem.IsWindows())
            {
                if (File.Exists(outputPath))
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = "explorer.exe",
                        Arguments = $"/select,\"{outputPath}\"",
                        UseShellExecute = true
                    });
                }
                else
                {
                    string dir = Path.GetDirectoryName(outputPath) ?? AppContext.BaseDirectory;
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = "explorer.exe",
                        Arguments = $"\"{dir}\"",
                        UseShellExecute = true
                    });
                }
            }
            else if (OperatingSystem.IsLinux())
            {
                string dir = Path.GetDirectoryName(outputPath) ?? AppContext.BaseDirectory;
                Process.Start(new ProcessStartInfo("xdg-open", dir) { UseShellExecute = true });
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to open folder: {ex.Message}");
        }

        return Task.CompletedTask;
    }
}
