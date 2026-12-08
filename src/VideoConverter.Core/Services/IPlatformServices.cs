using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using VideoConverter.Models;

namespace VideoConverter.Services;

public sealed class PickedInputFile
{
    public string FileName { get; init; } = string.Empty;
    public string? LocalPath { get; init; }
    public long SizeBytes { get; init; }
    public Func<CancellationToken, Task<Stream>>? OpenReadAsync { get; init; }
}

public interface IThemeService
{
    void ApplyTheme(bool isDark);
}

public interface IServerEndpointStore
{
    IReadOnlyList<ServerEndpointConfig> LoadEndpoints();
    void SaveEndpoints(IReadOnlyList<ServerEndpointConfig> endpoints);
    string? GetActiveEndpointId();
    void SaveActiveEndpointId(string? id);
}

public interface IRemoteEndpointSwitchable
{
    string CurrentBaseUrl { get; }
    bool HasConfiguredServer { get; }
    bool CanSwitchToLocal => false;
    Task SwitchBaseUrlAsync(string baseUrl, CancellationToken ct = default);
    Task SwitchToLocalAsync(CancellationToken ct = default) => Task.CompletedTask;
    Task<EngineStatusDto> TestEndpointAsync(string baseUrl, CancellationToken ct = default);
}

public interface IPlatformFileActions
{
    Task<IReadOnlyList<PickedInputFile>> PickVideoFilesAsync();
    Task<IReadOnlyList<string>> PickLocalFoldersAsync();
    Task<string?> PickOutputDirectoryAsync();
    Task<string?> PickFFmpegExecutableAsync();
    Task OpenOrDownloadOutputAsync(string taskId, string outputPath);
    void OpenUrl(string url) { }
}

public interface ITranscodeBackend
{
    PlatformCapabilities Capabilities { get; }

    event Action<QueueSnapshotDto>? QueueSnapshotReceived;
    event Action<TranscodeTaskDto>? TaskUpdated;
    event Action<EngineStatusDto>? EngineStatusUpdated;
    event Action<LogEntryDto>? LogAdded;

    Task<EngineStatusDto> GetEngineStatusAsync(CancellationToken ct = default);
    Task<EngineStatusDto> AutoDetectFFmpegAsync(CancellationToken ct = default);
    Task<EngineStatusDto> SetCustomFFmpegPathAsync(string path, CancellationToken ct = default);
    Task<EngineStatusDto> UpgradeFFmpegAsync(CancellationToken ct = default);

    Task<QueueSnapshotDto> GetQueueSnapshotAsync(CancellationToken ct = default);
    Task EnsureRealtimeConnectedAsync(CancellationToken ct = default) => Task.CompletedTask;
    Task<QueueSnapshotDto> AddLocalPathsAsync(IEnumerable<string> paths, ConversionProfile profile, bool saveToSource, string? outputDir, CancellationToken ct = default);
    Task<QueueSnapshotDto> AddUploadedFilesAsync(IEnumerable<PickedInputFile> files, ConversionProfile profile, bool saveToSource, string? outputDir, IProgress<double>? uploadProgress = null, CancellationToken ct = default);
    Task<ServerDirectoryListing> BrowseServerDirectoryAsync(string? path, bool forceRefresh = false, CancellationToken ct = default);
    Task<QueueSnapshotDto> AddServerPathsAsync(IEnumerable<string> serverPaths, ConversionProfile profile, bool saveToSource, string? outputDir, CancellationToken ct = default);

    Task StartAllAsync(StartQueueRequest request, CancellationToken ct = default);
    Task PauseTaskAsync(string taskId, CancellationToken ct = default);
    Task ResumeTaskAsync(string taskId, CancellationToken ct = default);
    Task CancelTaskAsync(string taskId, CancellationToken ct = default);
    Task PauseAllAsync(CancellationToken ct = default);
    Task ResumeAllAsync(CancellationToken ct = default);
    Task CancelAllAsync(CancellationToken ct = default);
    Task RemoveTaskAsync(string taskId, CancellationToken ct = default);
    Task<QueueSnapshotDto> RemoveTasksAsync(IReadOnlyList<string> taskIds, CancellationToken ct = default);
    Task ClearCompletedAsync(CancellationToken ct = default);
    Task ClearAllAsync(CancellationToken ct = default);
    Task CancelImportAsync(CancellationToken ct = default);
    Task<QueueSnapshotDto> SetMaxConcurrentTasksAsync(int maxConcurrentTasks, CancellationToken ct = default);
    Task<QueueSnapshotDto> ReorderTasksAsync(IReadOnlyList<string> taskIds, CancellationToken ct = default);
    Task RefreshPendingTasksAsync(ConversionProfile profile, bool saveToSource, string? outputDir, CancellationToken ct = default);
    string? GetOutputDownloadUrl(string taskId);
    Task<IReadOnlyList<LogEntryDto>> GetLogsAsync(CancellationToken ct = default);
    Task ClearLogsAsync(CancellationToken ct = default);
    string? GetLogsDownloadUrl();

    // Multi-server Samba / SMB2+3 share management & browsing
    Task<IReadOnlyList<SambaServerConfig>> GetSambaServersAsync(CancellationToken ct = default);
    Task<SambaServerConfig> SaveSambaServerAsync(SambaServerConfig server, CancellationToken ct = default);
    Task DeleteSambaServerAsync(string serverId, CancellationToken ct = default);
    Task<SambaConnectionTestResult> TestSambaConnectionAsync(SambaServerConfig server, CancellationToken ct = default);
    Task<SambaDirectoryListing> BrowseSambaDirectoryAsync(string serverId, string? shareName, string? relativePath, bool forceRefresh = false, CancellationToken ct = default);
    Task<QueueSnapshotDto> AddSambaPathsAsync(AddSambaPathsRequest request, CancellationToken ct = default);
}
