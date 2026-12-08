using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using VideoConverter.Models;
using VideoConverter.Services;

namespace VideoConverter.RemoteClient;

public class RemoteTranscodeBackend : ITranscodeBackend, IRemoteEndpointSwitchable, IAsyncDisposable
{
    private string _baseUrl = string.Empty;
    private HttpClient _http = null!;
    private HubConnection? _hub;
    private bool _hubStarted;
    private readonly Dictionary<string, ServerDirectoryListing> _serverBrowseCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, SambaDirectoryListing> _sambaBrowseCache = new(StringComparer.OrdinalIgnoreCase);

    public PlatformCapabilities Capabilities { get; }

    public string CurrentBaseUrl => _baseUrl;
    public bool HasConfiguredServer => !string.IsNullOrWhiteSpace(_baseUrl);

    public event Action<QueueSnapshotDto>? QueueSnapshotReceived;
    public event Action<TranscodeTaskDto>? TaskUpdated;
    public event Action<EngineStatusDto>? EngineStatusUpdated;
    public event Action<LogEntryDto>? LogAdded;

    public RemoteTranscodeBackend(string? baseUrl, PlatformCapabilities? capabilities = null)
    {
        Capabilities = capabilities ?? new PlatformCapabilities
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
            PlatformLabel = "Remote Server"
        };

        ConfigureClient(ServerEndpointConfig.NormalizeUrl(baseUrl));
    }

    private static string NormalizeConfiguredUrl(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        if (!Uri.TryCreate(raw, UriKind.Absolute, out Uri? uri)) return string.Empty;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return string.Empty;
        return raw.TrimEnd('/');
    }

    private void ConfigureClient(string? normalizedBaseUrl)
    {
        string url = NormalizeConfiguredUrl(normalizedBaseUrl);
        _baseUrl = url;
        _hubStarted = false;
        _hub = null;
        _serverBrowseCache.Clear();
        _sambaBrowseCache.Clear();

        try
        {
            _http = new HttpClient
            {
                BaseAddress = new Uri((string.IsNullOrWhiteSpace(url) ? "http://localhost:8080" : url) + "/"),
                Timeout = TimeSpan.FromMinutes(30)
            };

            if (string.IsNullOrWhiteSpace(url)) return;

            _hub = new HubConnectionBuilder()
                .WithUrl($"{url}/hubs/transcode")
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
        catch
        {
            _baseUrl = string.Empty;
            _hub = null;
            _http = new HttpClient
            {
                BaseAddress = new Uri("http://localhost:8080/"),
                Timeout = TimeSpan.FromMinutes(30)
            };
        }
    }

    public async Task SwitchBaseUrlAsync(string baseUrl, CancellationToken ct = default)
    {
        string normalized = ServerEndpointConfig.NormalizeUrl(baseUrl);
        if (string.IsNullOrWhiteSpace(normalized) || string.IsNullOrWhiteSpace(NormalizeConfiguredUrl(normalized)))
        {
            throw new ArgumentException("服务器地址格式无效，请输入如 http://10.0.0.4:8080", nameof(baseUrl));
        }

        var oldHub = _hub;
        var oldHttp = _http;

        ConfigureClient(normalized);

        if (oldHub != null)
        {
            try { await oldHub.DisposeAsync(); } catch { }
        }
        oldHttp?.Dispose();
    }

    public async Task<EngineStatusDto> TestEndpointAsync(string baseUrl, CancellationToken ct = default)
    {
        string normalized = ServerEndpointConfig.NormalizeUrl(baseUrl);
        if (string.IsNullOrWhiteSpace(normalized))
        {
            throw new ArgumentException("请输入有效的服务器地址，例如 http://10.0.0.4:8080", nameof(baseUrl));
        }

        using var testClient = new HttpClient
        {
            BaseAddress = new Uri(normalized + "/"),
            Timeout = TimeSpan.FromSeconds(6)
        };
        var resp = await testClient.GetAsync("api/engine/status", ct);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadFromJsonAsync(VideoConverterJsonContext.Default.EngineStatusDto, ct)
               ?? new EngineStatusDto();
    }

    private void EnsureConfigured()
    {
        if (!HasConfiguredServer)
        {
            throw new InvalidOperationException("尚未配置服务器地址，请先添加并连接服务器");
        }
    }

    private async Task EnsureHubConnectedAsync()
    {
        if (_hub == null || _hubStarted) return;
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
    {
        EnsureConfigured();
        return await _http.GetFromJsonAsync("api/engine/status", VideoConverterJsonContext.Default.EngineStatusDto, ct) ?? new EngineStatusDto();
    }

    public async Task<EngineStatusDto> AutoDetectFFmpegAsync(CancellationToken ct = default)
    {
        EnsureConfigured();
        _ = EnsureHubConnectedAsync();
        var resp = await _http.PostAsync("api/engine/detect", null, ct);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadFromJsonAsync(VideoConverterJsonContext.Default.EngineStatusDto, ct) ?? new EngineStatusDto();
    }

    public async Task<EngineStatusDto> SetCustomFFmpegPathAsync(string path, CancellationToken ct = default)
    {
        EnsureConfigured();
        var resp = await _http.PostAsJsonAsync("api/engine/ffmpeg-path", new SetFFmpegPathRequest { Path = path }, VideoConverterJsonContext.Default.SetFFmpegPathRequest, ct);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadFromJsonAsync(VideoConverterJsonContext.Default.EngineStatusDto, ct) ?? new EngineStatusDto();
    }

    public async Task<EngineStatusDto> UpgradeFFmpegAsync(CancellationToken ct = default)
    {
        EnsureConfigured();
        var resp = await _http.PostAsync("api/engine/upgrade", null, ct);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadFromJsonAsync(VideoConverterJsonContext.Default.EngineStatusDto, ct) ?? new EngineStatusDto();
    }

    public async Task<QueueSnapshotDto> GetQueueSnapshotAsync(CancellationToken ct = default)
    {
        EnsureConfigured();
        return await _http.GetFromJsonAsync("api/queue", VideoConverterJsonContext.Default.QueueSnapshotDto, ct) ?? new QueueSnapshotDto();
    }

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
        EnsureConfigured();
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(JsonSerializer.Serialize(profile, VideoConverterJsonContext.Default.ConversionProfile)), "profile");

        var fileList = files.ToList();
        var streamsToDispose = new List<Stream>();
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

    public async Task<ServerDirectoryListing> BrowseServerDirectoryAsync(string? path, bool forceRefresh = false, CancellationToken ct = default)
    {
        EnsureConfigured();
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
        EnsureConfigured();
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
    {
        EnsureConfigured();
        await _http.PostAsJsonAsync("api/queue/start", request, VideoConverterJsonContext.Default.StartQueueRequest, ct);
    }

    public async Task PauseTaskAsync(string taskId, CancellationToken ct = default)
    {
        EnsureConfigured();
        await _http.PostAsync($"api/tasks/{Uri.EscapeDataString(taskId)}/pause", null, ct);
    }

    public async Task ResumeTaskAsync(string taskId, CancellationToken ct = default)
    {
        EnsureConfigured();
        await _http.PostAsync($"api/tasks/{Uri.EscapeDataString(taskId)}/resume", null, ct);
    }

    public async Task CancelTaskAsync(string taskId, CancellationToken ct = default)
    {
        EnsureConfigured();
        await _http.PostAsync($"api/tasks/{Uri.EscapeDataString(taskId)}/cancel", null, ct);
    }

    public async Task PauseAllAsync(CancellationToken ct = default)
    {
        EnsureConfigured();
        await _http.PostAsync("api/queue/pause-all", null, ct);
    }

    public async Task ResumeAllAsync(CancellationToken ct = default)
    {
        EnsureConfigured();
        await _http.PostAsync("api/queue/resume-all", null, ct);
    }

    public async Task CancelAllAsync(CancellationToken ct = default)
    {
        EnsureConfigured();
        await _http.PostAsync("api/queue/cancel-all", null, ct);
    }

    public async Task RemoveTaskAsync(string taskId, CancellationToken ct = default)
    {
        EnsureConfigured();
        await _http.DeleteAsync($"api/tasks/{Uri.EscapeDataString(taskId)}", ct);
    }

    public async Task<QueueSnapshotDto> RemoveTasksAsync(IReadOnlyList<string> taskIds, CancellationToken ct = default)
    {
        EnsureConfigured();
        var req = new RemoveTasksRequest { TaskIds = taskIds.ToList() };
        var resp = await _http.PostAsJsonAsync("api/queue/remove-selected", req, VideoConverterJsonContext.Default.RemoveTasksRequest, ct);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadFromJsonAsync(VideoConverterJsonContext.Default.QueueSnapshotDto, ct) ?? new QueueSnapshotDto();
    }

    public async Task ClearCompletedAsync(CancellationToken ct = default)
    {
        EnsureConfigured();
        await _http.PostAsync("api/queue/clear-completed", null, ct);
    }

    public async Task ClearAllAsync(CancellationToken ct = default)
    {
        EnsureConfigured();
        await _http.PostAsync("api/queue/clear-all", null, ct);
    }

    public async Task CancelImportAsync(CancellationToken ct = default)
    {
        EnsureConfigured();
        await _http.PostAsync("api/queue/cancel-import", null, ct);
    }

    public async Task<QueueSnapshotDto> SetMaxConcurrentTasksAsync(int maxConcurrentTasks, CancellationToken ct = default)
    {
        EnsureConfigured();
        var req = new SetConcurrencyRequest { MaxConcurrentTasks = maxConcurrentTasks };
        var resp = await _http.PostAsJsonAsync("api/queue/concurrency", req, VideoConverterJsonContext.Default.SetConcurrencyRequest, ct);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadFromJsonAsync(VideoConverterJsonContext.Default.QueueSnapshotDto, ct) ?? new QueueSnapshotDto();
    }

    public async Task<QueueSnapshotDto> ReorderTasksAsync(IReadOnlyList<string> taskIds, CancellationToken ct = default)
    {
        EnsureConfigured();
        var req = new ReorderTasksRequest { TaskIds = taskIds.ToList() };
        var resp = await _http.PostAsJsonAsync("api/queue/reorder", req, VideoConverterJsonContext.Default.ReorderTasksRequest, ct);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadFromJsonAsync(VideoConverterJsonContext.Default.QueueSnapshotDto, ct) ?? new QueueSnapshotDto();
    }

    public async Task RefreshPendingTasksAsync(ConversionProfile profile, bool saveToSource, string? outputDir, CancellationToken ct = default)
    {
        EnsureConfigured();
        var req = new AddPathsRequest
        {
            Profile = profile,
            SaveToSourceDirectory = saveToSource,
            OutputDirectory = outputDir
        };
        await _http.PostAsJsonAsync("api/queue/refresh", req, VideoConverterJsonContext.Default.AddPathsRequest, ct);
    }

    public string? GetOutputDownloadUrl(string taskId)
        => HasConfiguredServer ? $"{_baseUrl}/api/tasks/{Uri.EscapeDataString(taskId)}/download" : null;

    public async Task<IReadOnlyList<LogEntryDto>> GetLogsAsync(CancellationToken ct = default)
    {
        EnsureConfigured();
        return await _http.GetFromJsonAsync("api/logs", VideoConverterJsonContext.Default.ListLogEntryDto, ct)
               ?? new List<LogEntryDto>();
    }

    public async Task ClearLogsAsync(CancellationToken ct = default)
    {
        EnsureConfigured();
        await _http.PostAsync("api/logs/clear", null, ct);
    }

    public string? GetLogsDownloadUrl()
        => HasConfiguredServer ? $"{_baseUrl}/api/logs/download" : null;

    public async Task<IReadOnlyList<SambaServerConfig>> GetSambaServersAsync(CancellationToken ct = default)
    {
        EnsureConfigured();
        return await _http.GetFromJsonAsync("api/samba/servers", VideoConverterJsonContext.Default.ListSambaServerConfig, ct)
               ?? new List<SambaServerConfig>();
    }

    public async Task<SambaServerConfig> SaveSambaServerAsync(SambaServerConfig server, CancellationToken ct = default)
    {
        EnsureConfigured();
        var resp = await _http.PostAsJsonAsync("api/samba/servers", server, VideoConverterJsonContext.Default.SambaServerConfig, ct);
        resp.EnsureSuccessStatusCode();
        var saved = await resp.Content.ReadFromJsonAsync(VideoConverterJsonContext.Default.SambaServerConfig, ct) ?? server;
        InvalidateSambaClientCache(saved.Id);
        return saved;
    }

    public async Task DeleteSambaServerAsync(string serverId, CancellationToken ct = default)
    {
        EnsureConfigured();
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
        EnsureConfigured();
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
        EnsureConfigured();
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
        EnsureConfigured();
        var resp = await _http.PostAsJsonAsync("api/samba/queue", request, VideoConverterJsonContext.Default.AddSambaPathsRequest, ct);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadFromJsonAsync(VideoConverterJsonContext.Default.QueueSnapshotDto, ct)
               ?? new QueueSnapshotDto();
    }

    public async ValueTask DisposeAsync()
    {
        if (_hub != null)
        {
            try { await _hub.DisposeAsync(); } catch { }
        }
        _http?.Dispose();
    }
}
