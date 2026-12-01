using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Runtime.Versioning;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using VideoConverter.Models;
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
public sealed class WebTranscodeBackend : ITranscodeBackend
{
    private readonly string _baseUrl;
    private readonly HttpClient _http;
    private readonly HubConnection _hub;
    private bool _hubStarted;

    public PlatformCapabilities Capabilities { get; } = new()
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
        PlatformLabel = "Web WASM · Linux Docker"
    };

    public event Action<QueueSnapshotDto>? QueueSnapshotReceived;
    public event Action<TranscodeTaskDto>? TaskUpdated;
    public event Action<EngineStatusDto>? EngineStatusUpdated;
    public event Action<LogEntryDto>? LogAdded;

    public WebTranscodeBackend(string baseUrl)
    {
        _baseUrl = baseUrl.TrimEnd('/');
        _http = new HttpClient
        {
            BaseAddress = new Uri(_baseUrl + "/"),
            Timeout = TimeSpan.FromMinutes(30)
        };

        _hub = new HubConnectionBuilder()
            .WithUrl($"{_baseUrl}/hubs/transcode")
            .AddJsonProtocol(options =>
            {
                options.PayloadSerializerOptions.TypeInfoResolverChain.Insert(0, VideoConverterJsonContext.Default);
            })
            .WithAutomaticReconnect()
            .Build();

        _hub.On<QueueSnapshotDto>("QueueSnapshotReceived", s => QueueSnapshotReceived?.Invoke(s));
        _hub.On<TranscodeTaskDto>("TaskUpdated", t => TaskUpdated?.Invoke(t));
        _hub.On<EngineStatusDto>("EngineStatusUpdated", e => EngineStatusUpdated?.Invoke(e));
        _hub.On<LogEntryDto>("LogAdded", l => LogAdded?.Invoke(l));
    }

    private async Task EnsureHubConnectedAsync()
    {
        if (_hubStarted) return;
        _hubStarted = true;
        try
        {
            await _hub.StartAsync();
        }
        catch
        {
            _hubStarted = false;
        }
    }

    public Task EnsureRealtimeConnectedAsync(CancellationToken ct = default)
        => EnsureHubConnectedAsync();

    public async Task<EngineStatusDto> GetEngineStatusAsync(CancellationToken ct = default)
        => await _http.GetFromJsonAsync("api/engine/status", VideoConverterJsonContext.Default.EngineStatusDto, ct) ?? new EngineStatusDto();

    public async Task<EngineStatusDto> AutoDetectFFmpegAsync(CancellationToken ct = default)
    {
        _ = EnsureHubConnectedAsync();
        var resp = await _http.PostAsync("api/engine/detect", null, ct);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadFromJsonAsync(VideoConverterJsonContext.Default.EngineStatusDto, ct) ?? new EngineStatusDto();
    }

    public async Task<EngineStatusDto> SetCustomFFmpegPathAsync(string path, CancellationToken ct = default)
    {
        var resp = await _http.PostAsJsonAsync("api/engine/ffmpeg-path", new SetFFmpegPathRequest { Path = path }, VideoConverterJsonContext.Default.SetFFmpegPathRequest, ct);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadFromJsonAsync(VideoConverterJsonContext.Default.EngineStatusDto, ct) ?? new EngineStatusDto();
    }

    public async Task<EngineStatusDto> UpgradeFFmpegAsync(CancellationToken ct = default)
    {
        var resp = await _http.PostAsync("api/engine/upgrade", null, ct);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadFromJsonAsync(VideoConverterJsonContext.Default.EngineStatusDto, ct) ?? new EngineStatusDto();
    }

    public async Task<QueueSnapshotDto> GetQueueSnapshotAsync(CancellationToken ct = default)
        => await _http.GetFromJsonAsync("api/queue", VideoConverterJsonContext.Default.QueueSnapshotDto, ct) ?? new QueueSnapshotDto();

    public Task<QueueSnapshotDto> AddLocalPathsAsync(
        IEnumerable<string> paths,
        ConversionProfile profile,
        bool saveToSource,
        string? outputDir,
        CancellationToken ct = default)
        => AddServerPathsAsync(paths, profile, saveToSource, outputDir, ct);

    public async Task<QueueSnapshotDto> AddUploadedFilesAsync(
        IEnumerable<PickedInputFile> files,
        ConversionProfile profile,
        bool saveToSource,
        string? outputDir,
        IProgress<double>? uploadProgress = null,
        CancellationToken ct = default)
    {
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(JsonSerializer.Serialize(profile, VideoConverterJsonContext.Default.ConversionProfile)), "profile");

        var fileList = files.ToList();
        var streamsToDispose = new List<System.IO.Stream>();
        try
        {
            for (int i = 0; i < fileList.Count; i++)
            {
                var file = fileList[i];
                if (file.OpenReadAsync == null) continue;
                var stream = await file.OpenReadAsync(ct);
                streamsToDispose.Add(stream);

                var sc = new StreamContent(stream, 81920);
                sc.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                form.Add(sc, "files", file.FileName);
                uploadProgress?.Report((double)(i + 1) / fileList.Count * 50.0);
            }

            var resp = await _http.PostAsync("api/queue/upload", form, ct);
            resp.EnsureSuccessStatusCode();
            uploadProgress?.Report(100.0);
            return await resp.Content.ReadFromJsonAsync(VideoConverterJsonContext.Default.QueueSnapshotDto, ct) ?? new QueueSnapshotDto();
        }
        finally
        {
            foreach (var s in streamsToDispose) await s.DisposeAsync();
        }
    }

    private readonly Dictionary<string, ServerDirectoryListing> _serverBrowseCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, SambaDirectoryListing> _sambaBrowseCache = new(StringComparer.OrdinalIgnoreCase);

    public async Task<ServerDirectoryListing> BrowseServerDirectoryAsync(string? path, bool forceRefresh = false, CancellationToken ct = default)
    {
        string cacheKey = path ?? string.Empty;
        if (!forceRefresh && _serverBrowseCache.TryGetValue(cacheKey, out var cached))
        {
            return cached;
        }

        var queryParts = new List<string>();
        if (!string.IsNullOrWhiteSpace(path))
            queryParts.Add($"path={Uri.EscapeDataString(path)}");
        if (forceRefresh)
            queryParts.Add("refresh=true");

        string query = queryParts.Count > 0 ? "?" + string.Join("&", queryParts) : string.Empty;
        var listing = await _http.GetFromJsonAsync($"api/browse{query}", VideoConverterJsonContext.Default.ServerDirectoryListing, ct)
            ?? new ServerDirectoryListing();

        _serverBrowseCache[cacheKey] = listing;
        if (!string.IsNullOrWhiteSpace(listing.CurrentPath))
        {
            _serverBrowseCache[listing.CurrentPath] = listing;
        }
        return listing;
    }

    public async Task<QueueSnapshotDto> AddServerPathsAsync(
        IEnumerable<string> serverPaths,
        ConversionProfile profile,
        bool saveToSource,
        string? outputDir,
        CancellationToken ct = default)
    {
        var req = new AddPathsRequest
        {
            Paths = serverPaths.ToList(),
            Profile = profile,
            SaveToSourceDirectory = saveToSource,
            OutputDirectory = outputDir
        };
        var resp = await _http.PostAsJsonAsync("api/queue/server-paths", req, VideoConverterJsonContext.Default.AddPathsRequest, ct);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadFromJsonAsync(VideoConverterJsonContext.Default.QueueSnapshotDto, ct) ?? new QueueSnapshotDto();
    }

    public async Task StartAllAsync(StartQueueRequest request, CancellationToken ct = default)
        => await _http.PostAsJsonAsync("api/queue/start", request, VideoConverterJsonContext.Default.StartQueueRequest, ct);

    public async Task PauseTaskAsync(string taskId, CancellationToken ct = default)
        => await _http.PostAsync($"api/tasks/{Uri.EscapeDataString(taskId)}/pause", null, ct);

    public async Task ResumeTaskAsync(string taskId, CancellationToken ct = default)
        => await _http.PostAsync($"api/tasks/{Uri.EscapeDataString(taskId)}/resume", null, ct);

    public async Task CancelTaskAsync(string taskId, CancellationToken ct = default)
        => await _http.PostAsync($"api/tasks/{Uri.EscapeDataString(taskId)}/cancel", null, ct);

    public async Task PauseAllAsync(CancellationToken ct = default)
        => await _http.PostAsync("api/queue/pause-all", null, ct);

    public async Task ResumeAllAsync(CancellationToken ct = default)
        => await _http.PostAsync("api/queue/resume-all", null, ct);

    public async Task CancelAllAsync(CancellationToken ct = default)
        => await _http.PostAsync("api/queue/cancel-all", null, ct);

    public async Task RemoveTaskAsync(string taskId, CancellationToken ct = default)
        => await _http.DeleteAsync($"api/tasks/{Uri.EscapeDataString(taskId)}", ct);

    public async Task<QueueSnapshotDto> RemoveTasksAsync(IReadOnlyList<string> taskIds, CancellationToken ct = default)
    {
        var req = new RemoveTasksRequest { TaskIds = taskIds.ToList() };
        var resp = await _http.PostAsJsonAsync("api/queue/remove-selected", req, VideoConverterJsonContext.Default.RemoveTasksRequest, ct);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadFromJsonAsync(VideoConverterJsonContext.Default.QueueSnapshotDto, ct) ?? new QueueSnapshotDto();
    }

    public async Task ClearCompletedAsync(CancellationToken ct = default)
        => await _http.PostAsync("api/queue/clear-completed", null, ct);

    public async Task ClearAllAsync(CancellationToken ct = default)
        => await _http.PostAsync("api/queue/clear-all", null, ct);

    public async Task CancelImportAsync(CancellationToken ct = default)
        => await _http.PostAsync("api/queue/cancel-import", null, ct);

    public async Task<QueueSnapshotDto> SetMaxConcurrentTasksAsync(int maxConcurrentTasks, CancellationToken ct = default)
    {
        var req = new SetConcurrencyRequest { MaxConcurrentTasks = maxConcurrentTasks };
        var resp = await _http.PostAsJsonAsync("api/queue/concurrency", req, VideoConverterJsonContext.Default.SetConcurrencyRequest, ct);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadFromJsonAsync(VideoConverterJsonContext.Default.QueueSnapshotDto, ct) ?? new QueueSnapshotDto();
    }

    public async Task<QueueSnapshotDto> ReorderTasksAsync(IReadOnlyList<string> taskIds, CancellationToken ct = default)
    {
        var req = new ReorderTasksRequest { TaskIds = taskIds.ToList() };
        var resp = await _http.PostAsJsonAsync("api/queue/reorder", req, VideoConverterJsonContext.Default.ReorderTasksRequest, ct);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadFromJsonAsync(VideoConverterJsonContext.Default.QueueSnapshotDto, ct) ?? new QueueSnapshotDto();
    }

    public async Task RefreshPendingTasksAsync(ConversionProfile profile, bool saveToSource, string? outputDir, CancellationToken ct = default)
    {
        var req = new AddPathsRequest
        {
            Profile = profile,
            SaveToSourceDirectory = saveToSource,
            OutputDirectory = outputDir
        };
        await _http.PostAsJsonAsync("api/queue/refresh", req, VideoConverterJsonContext.Default.AddPathsRequest, ct);
    }

    public string? GetOutputDownloadUrl(string taskId)
        => $"{_baseUrl}/api/tasks/{Uri.EscapeDataString(taskId)}/download";

    public async Task<IReadOnlyList<LogEntryDto>> GetLogsAsync(CancellationToken ct = default)
        => await _http.GetFromJsonAsync("api/logs", VideoConverterJsonContext.Default.ListLogEntryDto, ct)
           ?? new List<LogEntryDto>();

    public async Task ClearLogsAsync(CancellationToken ct = default)
        => await _http.PostAsync("api/logs/clear", null, ct);

    public string? GetLogsDownloadUrl()
        => $"{_baseUrl}/api/logs/download";

    public async Task<IReadOnlyList<SambaServerConfig>> GetSambaServersAsync(CancellationToken ct = default)
        => await _http.GetFromJsonAsync("api/samba/servers", VideoConverterJsonContext.Default.ListSambaServerConfig, ct)
           ?? new List<SambaServerConfig>();

    public async Task<SambaServerConfig> SaveSambaServerAsync(SambaServerConfig server, CancellationToken ct = default)
    {
        var resp = await _http.PostAsJsonAsync("api/samba/servers", server, VideoConverterJsonContext.Default.SambaServerConfig, ct);
        resp.EnsureSuccessStatusCode();
        var saved = await resp.Content.ReadFromJsonAsync(VideoConverterJsonContext.Default.SambaServerConfig, ct) ?? server;
        InvalidateSambaClientCache(saved.Id);
        return saved;
    }

    public async Task DeleteSambaServerAsync(string serverId, CancellationToken ct = default)
    {
        await _http.DeleteAsync($"api/samba/servers/{Uri.EscapeDataString(serverId)}", ct);
        InvalidateSambaClientCache(serverId);
    }

    private void InvalidateSambaClientCache(string serverId)
    {
        foreach (var key in _sambaBrowseCache.Keys.Where(k => k.StartsWith(serverId + "|", StringComparison.OrdinalIgnoreCase)).ToList())
        {
            _sambaBrowseCache.Remove(key);
        }
    }

    public async Task<SambaConnectionTestResult> TestSambaConnectionAsync(SambaServerConfig server, CancellationToken ct = default)
    {
        var resp = await _http.PostAsJsonAsync("api/samba/test", server, VideoConverterJsonContext.Default.SambaServerConfig, ct);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadFromJsonAsync(VideoConverterJsonContext.Default.SambaConnectionTestResult, ct)
               ?? new SambaConnectionTestResult { Success = false, Message = "未知错误" };
    }

    public async Task<SambaDirectoryListing> BrowseSambaDirectoryAsync(
        string serverId,
        string? shareName,
        string? relativePath,
        bool forceRefresh = false,
        CancellationToken ct = default)
    {
        string cacheKey = $"{serverId}|{shareName ?? string.Empty}|{relativePath ?? string.Empty}";
        if (!forceRefresh && _sambaBrowseCache.TryGetValue(cacheKey, out var cached))
        {
            return cached;
        }

        string url = $"api/samba/browse?serverId={Uri.EscapeDataString(serverId)}";
        if (!string.IsNullOrWhiteSpace(shareName))
            url += $"&shareName={Uri.EscapeDataString(shareName)}";
        if (!string.IsNullOrWhiteSpace(relativePath))
            url += $"&path={Uri.EscapeDataString(relativePath)}";
        if (forceRefresh)
            url += "&refresh=true";

        var resp = await _http.GetAsync(url, ct);
        if (!resp.IsSuccessStatusCode)
        {
            string msg = await resp.Content.ReadAsStringAsync(ct);
            throw new HttpRequestException($"浏览 Samba 目录失败 ({resp.StatusCode}): {msg}");
        }
        var listing = await resp.Content.ReadFromJsonAsync(VideoConverterJsonContext.Default.SambaDirectoryListing, ct)
               ?? new SambaDirectoryListing();
        _sambaBrowseCache[cacheKey] = listing;
        return listing;
    }

    public async Task<QueueSnapshotDto> AddSambaPathsAsync(AddSambaPathsRequest request, CancellationToken ct = default)
    {
        var resp = await _http.PostAsJsonAsync("api/samba/queue", request, VideoConverterJsonContext.Default.AddSambaPathsRequest, ct);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadFromJsonAsync(VideoConverterJsonContext.Default.QueueSnapshotDto, ct)
               ?? new QueueSnapshotDto();
    }
}
