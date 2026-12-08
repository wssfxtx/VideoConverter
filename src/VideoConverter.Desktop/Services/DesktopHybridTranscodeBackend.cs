using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using VideoConverter.Models;
using VideoConverter.RemoteClient;
using VideoConverter.Services;

namespace VideoConverter.Desktop.Services;

public sealed class DesktopHybridTranscodeBackend : ITranscodeBackend, IRemoteEndpointSwitchable
{
    private readonly LocalTranscodeBackend _localBackend;
    private readonly RemoteTranscodeBackend _remoteBackend;
    private bool _isRemoteMode;

    public DesktopHybridTranscodeBackend(LocalTranscodeBackend localBackend, string? initialRemoteUrl = null)
    {
        _localBackend = localBackend;
        _remoteBackend = new RemoteTranscodeBackend(initialRemoteUrl, new PlatformCapabilities
        {
            SupportsLocalFilePaths = false,
            SupportsFolderPicker = false,
            SupportsLocalFolderOpen = false,
            SupportsCustomFFmpegPicker = false,
            SupportsBrowserUpload = true,
            SupportsServerDirectoryBrowser = true,
            SupportsDownloadOutput = true,
            SupportsWindowChrome = true,
            SupportsSamba = true,
            SupportsServerSwitch = true,
            SupportsAppUpdate = true,
            AppUpdatePlatform = OperatingSystem.IsWindows()
                ? AppUpdatePlatform.Windows
                : OperatingSystem.IsMacOS()
                    ? AppUpdatePlatform.MacOS
                    : AppUpdatePlatform.Linux,
            PlatformLabel = "Desktop UI · Remote Server"
        });

        _isRemoteMode = _remoteBackend.HasConfiguredServer;

        _localBackend.QueueSnapshotReceived += s => { if (!_isRemoteMode) QueueSnapshotReceived?.Invoke(s); };
        _localBackend.TaskUpdated += t => { if (!_isRemoteMode) TaskUpdated?.Invoke(t); };
        _localBackend.EngineStatusUpdated += e => { if (!_isRemoteMode) EngineStatusUpdated?.Invoke(e); };
        _localBackend.LogAdded += l => { if (!_isRemoteMode) LogAdded?.Invoke(l); };

        _remoteBackend.QueueSnapshotReceived += s => { if (_isRemoteMode) QueueSnapshotReceived?.Invoke(s); };
        _remoteBackend.TaskUpdated += t => { if (_isRemoteMode) TaskUpdated?.Invoke(t); };
        _remoteBackend.EngineStatusUpdated += e => { if (_isRemoteMode) EngineStatusUpdated?.Invoke(e); };
        _remoteBackend.LogAdded += l => { if (_isRemoteMode) LogAdded?.Invoke(l); };
    }

    private ITranscodeBackend Active => _isRemoteMode ? _remoteBackend : _localBackend;

    public bool IsRemoteMode => _isRemoteMode;
    public PlatformCapabilities Capabilities => Active.Capabilities;

    public string CurrentBaseUrl => _isRemoteMode ? _remoteBackend.CurrentBaseUrl : string.Empty;
    public bool HasConfiguredServer => _isRemoteMode && _remoteBackend.HasConfiguredServer;
    public bool CanSwitchToLocal => true;

    public event Action<QueueSnapshotDto>? QueueSnapshotReceived;
    public event Action<TranscodeTaskDto>? TaskUpdated;
    public event Action<EngineStatusDto>? EngineStatusUpdated;
    public event Action<LogEntryDto>? LogAdded;

    public async Task SwitchBaseUrlAsync(string baseUrl, CancellationToken ct = default)
    {
        await _remoteBackend.SwitchBaseUrlAsync(baseUrl, ct);
        _isRemoteMode = true;
    }

    public Task SwitchToLocalAsync(CancellationToken ct = default)
    {
        _isRemoteMode = false;
        return Task.CompletedTask;
    }

    public Task<EngineStatusDto> TestEndpointAsync(string baseUrl, CancellationToken ct = default)
        => _remoteBackend.TestEndpointAsync(baseUrl, ct);

    public Task<EngineStatusDto> GetEngineStatusAsync(CancellationToken ct = default) => Active.GetEngineStatusAsync(ct);
    public Task<EngineStatusDto> AutoDetectFFmpegAsync(CancellationToken ct = default) => Active.AutoDetectFFmpegAsync(ct);
    public Task<EngineStatusDto> SetCustomFFmpegPathAsync(string path, CancellationToken ct = default) => Active.SetCustomFFmpegPathAsync(path, ct);
    public Task<EngineStatusDto> UpgradeFFmpegAsync(CancellationToken ct = default) => Active.UpgradeFFmpegAsync(ct);
    public Task<QueueSnapshotDto> GetQueueSnapshotAsync(CancellationToken ct = default) => Active.GetQueueSnapshotAsync(ct);
    public Task EnsureRealtimeConnectedAsync(CancellationToken ct = default) => Active.EnsureRealtimeConnectedAsync(ct);
    public Task<QueueSnapshotDto> AddLocalPathsAsync(IEnumerable<string> paths, ConversionProfile profile, bool saveToSource, string? outputDir, CancellationToken ct = default) => Active.AddLocalPathsAsync(paths, profile, saveToSource, outputDir, ct);
    public Task<QueueSnapshotDto> AddUploadedFilesAsync(IEnumerable<PickedInputFile> files, ConversionProfile profile, bool saveToSource, string? outputDir, IProgress<double>? uploadProgress = null, CancellationToken ct = default) => Active.AddUploadedFilesAsync(files, profile, saveToSource, outputDir, uploadProgress, ct);
    public Task<ServerDirectoryListing> BrowseServerDirectoryAsync(string? path, bool forceRefresh = false, CancellationToken ct = default) => Active.BrowseServerDirectoryAsync(path, forceRefresh, ct);
    public Task<QueueSnapshotDto> AddServerPathsAsync(IEnumerable<string> serverPaths, ConversionProfile profile, bool saveToSource, string? outputDir, CancellationToken ct = default) => Active.AddServerPathsAsync(serverPaths, profile, saveToSource, outputDir, ct);
    public Task StartAllAsync(StartQueueRequest request, CancellationToken ct = default) => Active.StartAllAsync(request, ct);
    public Task PauseTaskAsync(string taskId, CancellationToken ct = default) => Active.PauseTaskAsync(taskId, ct);
    public Task ResumeTaskAsync(string taskId, CancellationToken ct = default) => Active.ResumeTaskAsync(taskId, ct);
    public Task CancelTaskAsync(string taskId, CancellationToken ct = default) => Active.CancelTaskAsync(taskId, ct);
    public Task PauseAllAsync(CancellationToken ct = default) => Active.PauseAllAsync(ct);
    public Task ResumeAllAsync(CancellationToken ct = default) => Active.ResumeAllAsync(ct);
    public Task CancelAllAsync(CancellationToken ct = default) => Active.CancelAllAsync(ct);
    public Task RemoveTaskAsync(string taskId, CancellationToken ct = default) => Active.RemoveTaskAsync(taskId, ct);
    public Task<QueueSnapshotDto> RemoveTasksAsync(IReadOnlyList<string> taskIds, CancellationToken ct = default) => Active.RemoveTasksAsync(taskIds, ct);
    public Task ClearCompletedAsync(CancellationToken ct = default) => Active.ClearCompletedAsync(ct);
    public Task ClearAllAsync(CancellationToken ct = default) => Active.ClearAllAsync(ct);
    public Task CancelImportAsync(CancellationToken ct = default) => Active.CancelImportAsync(ct);
    public Task<QueueSnapshotDto> SetMaxConcurrentTasksAsync(int maxConcurrentTasks, CancellationToken ct = default) => Active.SetMaxConcurrentTasksAsync(maxConcurrentTasks, ct);
    public Task<QueueSnapshotDto> ReorderTasksAsync(IReadOnlyList<string> taskIds, CancellationToken ct = default) => Active.ReorderTasksAsync(taskIds, ct);
    public Task RefreshPendingTasksAsync(ConversionProfile profile, bool saveToSource, string? outputDir, CancellationToken ct = default) => Active.RefreshPendingTasksAsync(profile, saveToSource, outputDir, ct);
    public string? GetOutputDownloadUrl(string taskId) => Active.GetOutputDownloadUrl(taskId);
    public Task<IReadOnlyList<LogEntryDto>> GetLogsAsync(CancellationToken ct = default) => Active.GetLogsAsync(ct);
    public Task ClearLogsAsync(CancellationToken ct = default) => Active.ClearLogsAsync(ct);
    public string? GetLogsDownloadUrl() => Active.GetLogsDownloadUrl();
    public Task<IReadOnlyList<SambaServerConfig>> GetSambaServersAsync(CancellationToken ct = default) => Active.GetSambaServersAsync(ct);
    public Task<SambaServerConfig> SaveSambaServerAsync(SambaServerConfig server, CancellationToken ct = default) => Active.SaveSambaServerAsync(server, ct);
    public Task DeleteSambaServerAsync(string serverId, CancellationToken ct = default) => Active.DeleteSambaServerAsync(serverId, ct);
    public Task<SambaConnectionTestResult> TestSambaConnectionAsync(SambaServerConfig server, CancellationToken ct = default) => Active.TestSambaConnectionAsync(server, ct);
    public Task<SambaDirectoryListing> BrowseSambaDirectoryAsync(string serverId, string? shareName, string? relativePath, bool forceRefresh = false, CancellationToken ct = default) => Active.BrowseSambaDirectoryAsync(serverId, shareName, relativePath, forceRefresh, ct);
    public Task<QueueSnapshotDto> AddSambaPathsAsync(AddSambaPathsRequest request, CancellationToken ct = default) => Active.AddSambaPathsAsync(request, ct);
}
