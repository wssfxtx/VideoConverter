using System;
using System.Collections.Generic;

namespace VideoConverter.Models;

public class PlatformCapabilities
{
    public bool SupportsLocalFilePaths { get; set; }
    public bool SupportsFolderPicker { get; set; }
    public bool SupportsLocalFolderOpen { get; set; }
    public bool SupportsCustomFFmpegPicker { get; set; }
    public bool SupportsBrowserUpload { get; set; }
    public bool SupportsServerDirectoryBrowser { get; set; }
    public bool SupportsDownloadOutput { get; set; }
    public bool SupportsWindowChrome { get; set; }
    public bool SupportsSamba { get; set; } = true;
    public bool SupportsServerSwitch { get; set; }
    public bool SupportsAppUpdate { get; set; }
    public AppUpdatePlatform AppUpdatePlatform { get; set; } = AppUpdatePlatform.Windows;
    public string PlatformLabel { get; set; } = "Desktop";
}

public enum AppUpdatePlatform
{
    Windows,
    Android,
    Linux,
    MacOS
}

public class ServerEndpointConfig
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
    public bool IsDefault { get; set; }

    public string DisplayTitle => !string.IsNullOrWhiteSpace(Name) ? Name : Url;

    public static string NormalizeUrl(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        string trimmed = raw.Trim().TrimEnd('/');
        if (!trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = "http://" + trimmed;
        }
        return trimmed;
    }
}

public class ServerEndpointStoreData
{
    public string? ActiveEndpointId { get; set; }
    public List<ServerEndpointConfig> Endpoints { get; set; } = new();
}

public class EngineStatusDto
{
    public string OperatingSystem { get; set; } = string.Empty;
    public string Architecture { get; set; } = string.Empty;
    public string PlatformRid { get; set; } = string.Empty;
    public bool IsFFmpegAvailable { get; set; }
    public string? FfmpegLocation { get; set; }
    public string FfmpegVersion { get; set; } = string.Empty;
    public bool HasUpdate { get; set; }
    public string? LatestVersion { get; set; }
    public bool IsDownloadingFFmpeg { get; set; }
    public double DownloadProgress { get; set; }
    public string DownloadStatus { get; set; } = string.Empty;
    public string? HardwareStatusSummary { get; set; }
    public HardwareVendor RecommendedVendor { get; set; } = HardwareVendor.CPU;
    public List<HardwareOption> HardwareOptions { get; set; } = new();
}

public enum TaskKind
{
    Normal = 0,
    Merge = 1
}

public class TranscodeTaskDto
{
    public string Id { get; set; } = string.Empty;
    public TaskKind Kind { get; set; } = TaskKind.Normal;
    public List<string> MergeSourcePaths { get; set; } = new();
    public string SourcePath { get; set; } = string.Empty;
    public string OutputPath { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public VideoFileInfo FileInfo { get; set; } = new();
    public ConversionTaskStatus Status { get; set; } = ConversionTaskStatus.Ready;
    public double Progress { get; set; }
    public double Fps { get; set; }
    public string Speed { get; set; } = "0.0x";
    public TimeSpan CurrentTime { get; set; }
    public string Eta { get; set; } = "--:--";
    public string ErrorMessage { get; set; } = string.Empty;
    public string TargetResolution { get; set; } = "保持原始尺寸";
    public string CodecSummary { get; set; } = "HEVC / MP4";
    public string EngineBadge { get; set; } = "硬件加速就绪";
    public string EngineColorHex { get; set; } = "#10B981";
    public bool SourceDeleted { get; set; }
    public bool CanDownload { get; set; }
    public bool IsUploadedSource { get; set; }
    public long OutputSizeBytes { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public double ElapsedSeconds { get; set; }
}

public class QueueSnapshotDto
{
    public bool IsRunning { get; set; }
    public bool IsAllPaused { get; set; }
    public double GlobalProgress { get; set; }
    public string GlobalSpeed { get; set; } = "0.0x";
    public string StatusSummary { get; set; } = string.Empty;
    public bool IsImporting { get; set; }
    public double ImportProgress { get; set; }
    public string ImportStatusText { get; set; } = string.Empty;
    public DateTimeOffset? BatchStartedAt { get; set; }
    public DateTimeOffset? BatchCompletedAt { get; set; }
    public double BatchElapsedSeconds { get; set; }
    public int MaxConcurrentTasks { get; set; } = 1;
    public List<TranscodeTaskDto> Tasks { get; set; } = new();
}

public class PersistedQueueState
{
    public QueueSnapshotDto Snapshot { get; set; } = new();
    public bool WasRunning { get; set; }
    public StartQueueRequest? LastStartRequest { get; set; }
}

public class LogEntryDto
{
    public string Id { get; set; } = string.Empty;
    public DateTimeOffset Timestamp { get; set; } = DateTimeOffset.Now;
    public string Level { get; set; } = "INFO";
    public string Category { get; set; } = "System";
    public string Message { get; set; } = string.Empty;
}

public class ServerDirectoryEntry
{
    public string Name { get; set; } = string.Empty;
    public string FullPath { get; set; } = string.Empty;
    public bool IsDirectory { get; set; }
    public long SizeBytes { get; set; }
    public bool IsVideo { get; set; }
}

public class ServerDirectoryListing
{
    public string CurrentPath { get; set; } = string.Empty;
    public string? ParentPath { get; set; }
    public List<string> RootPaths { get; set; } = new();
    public List<ServerDirectoryEntry> Entries { get; set; } = new();
}

public class StartQueueRequest
{
    public ConversionProfile Profile { get; set; } = new();
    public bool DeleteSourceAfterConversion { get; set; }
    public bool SaveToSourceDirectory { get; set; } = true;
    public string? OutputDirectory { get; set; }
    public List<string>? TaskOrderIds { get; set; }
    public int? MaxConcurrentTasks { get; set; }
}

public class SetConcurrencyRequest
{
    public int MaxConcurrentTasks { get; set; } = 1;
}

public class ReorderTasksRequest
{
    public List<string> TaskIds { get; set; } = new();
}

public class RemoveTasksRequest
{
    public List<string> TaskIds { get; set; } = new();
}

public class AddPathsRequest
{
    public List<string> Paths { get; set; } = new();
    public ConversionProfile Profile { get; set; } = new();
    public bool SaveToSourceDirectory { get; set; } = true;
    public string? OutputDirectory { get; set; }
}

public class SetFFmpegPathRequest
{
    public string Path { get; set; } = string.Empty;
}
