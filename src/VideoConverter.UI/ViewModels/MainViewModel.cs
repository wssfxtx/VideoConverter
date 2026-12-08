using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Styling;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VideoConverter.Models;
using VideoConverter.Services;

namespace VideoConverter.ViewModels;

public interface IWindowController
{
    void Minimize();
    void ToggleMaximize();
    void Close();
}

public partial class ServerBrowserEntryViewModel : ObservableObject
{
    public ServerDirectoryEntry Entry { get; }

    [ObservableProperty]
    private bool _isSelected;

    public string Name => Entry.Name;
    public string FullPath => Entry.FullPath;
    public bool IsDirectory => Entry.IsDirectory;
    public bool IsVideo => Entry.IsVideo;
    public string Icon => Entry.IsDirectory ? "📁" : "🎞️";
    public string SizeText => Entry.IsDirectory ? "文件夹" : VideoFileInfo.FormatByteSize(Entry.SizeBytes);

    public ServerBrowserEntryViewModel(ServerDirectoryEntry entry)
    {
        Entry = entry;
    }
}

public partial class SambaBrowserEntryViewModel : ObservableObject
{
    public SambaDirectoryEntry Entry { get; }

    [ObservableProperty]
    private bool _isSelected;

    public string Name => Entry.Name;
    public string ShareName => Entry.ShareName;
    public string RelativePath => Entry.RelativePath;
    public string FullSambaUri => Entry.FullSambaUri;
    public bool IsShare => Entry.IsShare;
    public bool IsDirectory => Entry.IsDirectory;
    public bool IsVideo => Entry.IsVideo;
    public bool CanSelect => !Entry.IsShare;
    public string SizeText => Entry.IsShare
        ? "共享根目录"
        : Entry.IsDirectory
            ? "文件夹"
            : VideoFileInfo.FormatByteSize(Entry.SizeBytes);

    public SambaBrowserEntryViewModel(SambaDirectoryEntry entry)
    {
        Entry = entry;
    }
}

public sealed class LogEntryViewModel
{
    public LogEntryDto Entry { get; }
    public string TimeText => Entry.Timestamp.ToLocalTime().ToString("HH:mm:ss");
    public string Level => Entry.Level;
    public string Category => Entry.Category;
    public string Message => Entry.Message;
    public bool IsErrorOrWarning => Entry.Level is "ERROR" or "WARN";
    public string LevelColorHex => Entry.Level switch
    {
        "ERROR" => "#EF4444",
        "WARN" => "#D97706",
        _ => "#0284C7"
    };

    public LogEntryViewModel(LogEntryDto entry) => Entry = entry;
}

public partial class MainViewModel : ViewModelBase
{
    private readonly ITranscodeBackend _backend;
    private readonly IPlatformFileActions _fileActions;
    private readonly IAppSettingsService _settingsService;
    private readonly IThemeService? _themeService;
    private readonly IServerEndpointStore? _serverEndpointStore;
    private readonly IAppUpdateService _appUpdateService;
    private string? _appDownloadUrl;
    private string? _appReleaseUrl;
    private const string AppReleasePageUrl = "https://github.com/wssfxtx/VideoConverter/releases/latest";

    public PlatformCapabilities Capabilities => _backend.Capabilities;
    public IWindowController? WindowController { get; set; }

    [ObservableProperty]
    private ObservableCollection<HardwareOption> _hardwareOptions = new();

    [ObservableProperty]
    private HardwareOption? _selectedHardware;

    [ObservableProperty]
    private string _gpuStatusText = "检测中...";

    [ObservableProperty]
    private bool _isGpuActive = false;

    [ObservableProperty]
    private VideoCodecType _selectedCodec = VideoCodecType.HEVC;

    [ObservableProperty]
    private ContainerFormat _selectedContainer = ContainerFormat.MP4;

    [ObservableProperty]
    private ResolutionPreset _selectedResolution = ResolutionPreset.Original;

    [ObservableProperty]
    private int _customLongEdge = 1920;

    [ObservableProperty]
    private int _qualityValue = 27;

    [ObservableProperty]
    private string _estimatedBitrate = "1.7 ~ 2.5 Mbps";

    [ObservableProperty]
    private string _qualityTierName = "平衡推荐 (2Mbps 黄金档)";

    [ObservableProperty]
    private string _qualityAdvice = "画质与体积的最佳黄金平衡";

    [ObservableProperty]
    private bool _copyAudio = true;

    [ObservableProperty]
    private bool _skipIfSourceBitrateLower = true;

    [ObservableProperty]
    private bool _mergeVideos;

    [ObservableProperty]
    private string _outputDirectory = string.Empty;

    [ObservableProperty]
    private string _outputSuffix = "_converted";

    [ObservableProperty]
    private bool _saveToSourceDirectory = true;

    [ObservableProperty]
    private bool _deleteSourceAfterConversion = false;

    [ObservableProperty]
    private int _maxConcurrentTasks = 1;

    private bool _suppressConcurrencySync;

    public IReadOnlyList<int> AvailableConcurrencyOptions { get; } = new[] { 1, 2, 3, 4, 6, 8 };

    [ObservableProperty]
    private string _outputDirectoryPlaceholder = "保存在各个视频源文件同级目录 (保持子文件夹结构)";

    [ObservableProperty]
    private ObservableCollection<TaskItemViewModel> _tasks = new();

    private readonly Dictionary<string, TaskItemViewModel> _tasksById = new();
    private double _totalProgressSum;

    [ObservableProperty]
    private ObservableCollection<TaskItemViewModel> _filteredTasks = new();

    public IReadOnlyList<string> AvailableStatusFilters { get; } = new[]
    {
        "全部", "就绪", "转换中", "已暂停", "已完成", "已跳过", "失败", "已取消"
    };

    [ObservableProperty]
    private string _selectedStatusFilter = "全部";

    public bool HasFilteredTasks => FilteredTasks.Count > 0;

    partial void OnSelectedStatusFilterChanged(string value)
    {
        RebuildFilteredTasks();
        SyncTaskSelectionState();
    }

    [ObservableProperty]
    private bool _isAllTasksSelected;

    public int SelectedTaskCount => FilteredTasks.Count(t => t.IsSelected);
    public bool HasSelectedTasks => FilteredTasks.Any(t => t.IsSelected);
    public string SelectedTaskSummary => SelectedTaskCount > 0
        ? $"已选 {SelectedTaskCount} / {FilteredTasks.Count} 项"
        : string.Equals(SelectedStatusFilter, "全部", StringComparison.Ordinal)
            ? $"共 {Tasks.Count} 项任务"
            : $"筛选 {FilteredTasks.Count} / 共 {Tasks.Count} 项";
    public string RemoveSelectedButtonText => SelectedTaskCount > 0
        ? $"删除所选 ({SelectedTaskCount})"
        : "删除所选";

    partial void OnIsAllTasksSelectedChanged(bool value)
    {
        if (_isSyncingSelectAll) return;
        ApplySelectAllState(
            FilteredTasks,
            static _ => true,
            static (t, v) => t.IsSelected = v,
            value,
            SyncTaskSelectionState);
    }

    private void SyncTaskSelectionState()
    {
        _isSyncingSelectAll = true;
        try
        {
            IsAllTasksSelected = FilteredTasks.Count > 0 && FilteredTasks.All(t => t.IsSelected);
            OnPropertyChanged(nameof(SelectedTaskCount));
            OnPropertyChanged(nameof(HasSelectedTasks));
            OnPropertyChanged(nameof(SelectedTaskSummary));
            OnPropertyChanged(nameof(RemoveSelectedButtonText));
        }
        finally
        {
            _isSyncingSelectAll = false;
        }
    }

    private void OnTaskPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (!_isSyncingSelectAll && string.Equals(e.PropertyName, nameof(TaskItemViewModel.IsSelected), StringComparison.Ordinal))
        {
            SyncTaskSelectionState();
        }
    }

    [ObservableProperty]
    private string _sortColumn = string.Empty;

    [ObservableProperty]
    private bool _sortAscending = true;

    [ObservableProperty]
    private string _sortHintText = "点击任意表头可排序，系统将严格按当前列表顺序依次转码";

    public bool IsSortedByStatus => SortColumn == "Status";
    public bool IsSortedByFileName => SortColumn == "FileName";
    public bool IsSortedBySourcePath => SortColumn == "SourcePath";
    public bool IsSortedBySize => SortColumn == "Size";
    public bool IsSortedByBitrate => SortColumn == "Bitrate";
    public bool IsSortedByOutputSize => SortColumn == "OutputSize";
    public bool IsSortedByResolution => SortColumn == "Resolution";
    public bool IsSortedByProgress => SortColumn == "Progress";
    public bool IsSortDescending => !SortAscending;

    partial void OnSortColumnChanged(string value) => NotifySortIndicators();
    partial void OnSortAscendingChanged(bool value) => NotifySortIndicators();

    private void NotifySortIndicators()
    {
        OnPropertyChanged(nameof(IsSortedByStatus));
        OnPropertyChanged(nameof(IsSortedByFileName));
        OnPropertyChanged(nameof(IsSortedBySourcePath));
        OnPropertyChanged(nameof(IsSortedBySize));
        OnPropertyChanged(nameof(IsSortedByBitrate));
        OnPropertyChanged(nameof(IsSortedByOutputSize));
        OnPropertyChanged(nameof(IsSortedByResolution));
        OnPropertyChanged(nameof(IsSortedByProgress));
        OnPropertyChanged(nameof(IsSortDescending));
    }

    [ObservableProperty]
    private bool _isRunning = false;

    [ObservableProperty]
    private bool _isAllPaused = false;

    [ObservableProperty]
    private bool _isClearAllConfirmOpen = false;

    [ObservableProperty]
    private string _clearAllConfirmMessage = string.Empty;

    public bool HasProcessedTasks => Tasks.Any(t =>
        t.Status == ConversionTaskStatus.Completed ||
        t.Status == ConversionTaskStatus.Skipped ||
        t.Status == ConversionTaskStatus.Cancelled ||
        t.Status == ConversionTaskStatus.Failed);

    [ObservableProperty]
    private double _globalProgress = 0;

    [ObservableProperty]
    private string _globalSpeed = "0.0x";

    [ObservableProperty]
    private string _statusSummary = "等待添加视频文件或文件夹";

    [ObservableProperty]
    private string _ffmpegLocation = "自动检测中...";

    [ObservableProperty]
    private bool _isFFmpegAvailable = false;

    [ObservableProperty]
    private string _ffmpegVersion = string.Empty;

    [ObservableProperty]
    private string _ffmpegStatusColor = "#808A9D";

    [ObservableProperty]
    private string _ffmpegStatusBadge = "检测中...";

    [ObservableProperty]
    private string _platformBadgeText = "CORE .NET 10";

    [ObservableProperty]
    private bool _hasUpdate = false;

    [ObservableProperty]
    private bool _showUpdateBanner = false;

    [ObservableProperty]
    private string _latestVersion = string.Empty;

    [ObservableProperty]
    private bool _showAppUpdateBanner = false;

    [ObservableProperty]
    private string _appLatestVersionText = string.Empty;

    [ObservableProperty]
    private string _appCurrentVersionText = string.Empty;

    [ObservableProperty]
    private bool _isDownloadingFFmpeg = false;

    [ObservableProperty]
    private double _ffmpegDownloadProgress = 0;

    [ObservableProperty]
    private string _ffmpegDownloadStatus = string.Empty;

    [ObservableProperty]
    private bool _isUploadingFiles = false;

    [ObservableProperty]
    private double _uploadProgress = 0;

    [ObservableProperty]
    private bool _isImportingFiles = false;

    [ObservableProperty]
    private double _importProgress = 0;

    [ObservableProperty]
    private string _importStatusText = string.Empty;

    public bool CanBrowseOutputDirectory => Capabilities.SupportsFolderPicker || Capabilities.SupportsServerDirectoryBrowser;

    [ObservableProperty]
    private bool _isServerBrowserOpen = false;

    [ObservableProperty]
    private bool _isPickingServerOutputDirectory = false;

    public string ServerBrowserTitle => IsPickingServerOutputDirectory
        ? "选择服务器输出目录 (Mode C)"
        : "服务器挂载目录浏览器 (Mode C)";

    public string ServerBrowserHint => IsPickingServerOutputDirectory
        ? "提示：双击文件夹进入目录，或勾选一个子文件夹后点击「设为输出目录」"
        : "提示：双击文件夹即可进入目录";

    public string PreviewServerOutputDirectory
    {
        get
        {
            var checkedDir = ServerEntries.FirstOrDefault(e => e.IsSelected && e.IsDirectory);
            return checkedDir?.FullPath ?? ServerCurrentPath;
        }
    }

    partial void OnIsPickingServerOutputDirectoryChanged(bool value)
    {
        OnPropertyChanged(nameof(ServerBrowserTitle));
        OnPropertyChanged(nameof(ServerBrowserHint));
        OnPropertyChanged(nameof(PreviewServerOutputDirectory));
    }

    [ObservableProperty]
    private bool _isServerLoading = false;

    [ObservableProperty]
    private string _serverCurrentPath = string.Empty;

    [ObservableProperty]
    private string? _serverParentPath;

    [ObservableProperty]
    private ObservableCollection<string> _serverRootPaths = new();

    [ObservableProperty]
    private ObservableCollection<ServerBrowserEntryViewModel> _serverEntries = new();

    [ObservableProperty]
    private bool _isAllServerEntriesSelected;

    public string ServerSelectionSummary => ServerEntries.Count == 0
        ? "全选当前目录"
        : $"全选当前目录 (已选 {ServerEntries.Count(e => e.IsSelected)} / {ServerEntries.Count})";

    // ================= MULTI-SERVER SAMBA STATE =================
    [ObservableProperty]
    private bool _isSambaBrowserOpen = false;

    [ObservableProperty]
    private bool _isSambaEditorOpen = false;

    [ObservableProperty]
    private bool _isSambaLoading = false;

    [ObservableProperty]
    private ObservableCollection<SambaServerConfig> _sambaServers = new();

    [ObservableProperty]
    private SambaServerConfig? _selectedSambaServer;

    [ObservableProperty]
    private string _sambaCurrentShare = string.Empty;

    [ObservableProperty]
    private string _sambaCurrentPath = string.Empty;

    [ObservableProperty]
    private string? _sambaParentShare;

    [ObservableProperty]
    private string? _sambaParentPath;

    [ObservableProperty]
    private ObservableCollection<SambaBrowserEntryViewModel> _sambaEntries = new();

    [ObservableProperty]
    private bool _isAllSambaEntriesSelected;

    public bool HasSelectableSambaEntries => SambaEntries.Any(e => e.CanSelect);

    public string SambaSelectionSummary
    {
        get
        {
            int total = SambaEntries.Count(e => e.CanSelect);
            if (total == 0) return "全选当前目录";
            int selected = SambaEntries.Count(e => e.CanSelect && e.IsSelected);
            return $"全选当前目录 (已选 {selected} / {total})";
        }
    }

    private bool _isSyncingSelectAll;
    private CancellationTokenSource? _importCts;

    [ObservableProperty]
    private DateTimeOffset? _batchStartedAt;

    [ObservableProperty]
    private DateTimeOffset? _batchCompletedAt;

    [ObservableProperty]
    private double _batchElapsedSeconds;

    [ObservableProperty]
    private bool _isLogViewerOpen;

    [ObservableProperty]
    private bool _showErrorsOnly;

    [ObservableProperty]
    private int _logErrorCount;

    [ObservableProperty]
    private ObservableCollection<LogEntryViewModel> _logEntries = new();

    [ObservableProperty]
    private ObservableCollection<LogEntryViewModel> _filteredLogEntries = new();

    public bool HasLogErrors => LogErrorCount > 0;
    public bool CanDownloadLogs => !string.IsNullOrWhiteSpace(_backend.GetLogsDownloadUrl());
    public bool HasBatchTiming => BatchStartedAt != null;
    public string BatchStartedAtText => BatchStartedAt?.ToLocalTime().ToString("HH:mm:ss") ?? "--";
    public string BatchCompletedAtText => BatchCompletedAt?.ToLocalTime().ToString("HH:mm:ss") ?? (IsRunning ? "转码中" : "--");
    public string BatchElapsedText => BatchStartedAt == null ? "--" : TaskItemViewModel.FormatElapsedSeconds(BatchElapsedSeconds);

    partial void OnBatchStartedAtChanged(DateTimeOffset? value) => NotifyBatchTimingChanged();
    partial void OnBatchCompletedAtChanged(DateTimeOffset? value) => NotifyBatchTimingChanged();
    partial void OnBatchElapsedSecondsChanged(double value) => NotifyBatchTimingChanged();
    partial void OnShowErrorsOnlyChanged(bool value) => RebuildFilteredLogs();

    private void NotifyBatchTimingChanged()
    {
        OnPropertyChanged(nameof(HasBatchTiming));
        OnPropertyChanged(nameof(BatchStartedAtText));
        OnPropertyChanged(nameof(BatchCompletedAtText));
        OnPropertyChanged(nameof(BatchElapsedText));
    }

    [ObservableProperty]
    private string _sambaStatusMessage = "选择左侧已保存的 Samba 服务器，或点击“新增服务器”进行挂载";

    [ObservableProperty]
    private string _sambaEditingId = string.Empty;

    [ObservableProperty]
    private string _sambaEditName = string.Empty;

    [ObservableProperty]
    private string _sambaEditHost = string.Empty;

    [ObservableProperty]
    private int _sambaEditPort = 445;

    [ObservableProperty]
    private string _sambaEditShareName = string.Empty;

    [ObservableProperty]
    private string _sambaEditBasePath = string.Empty;

    [ObservableProperty]
    private string _sambaEditUsername = string.Empty;

    [ObservableProperty]
    private string _sambaEditPassword = string.Empty;

    [ObservableProperty]
    private string _sambaEditDomain = string.Empty;

    [ObservableProperty]
    private bool _isDarkTheme;

    [ObservableProperty]
    private string _themeIcon = "🌙";

    [ObservableProperty]
    private string _themeText = "深色";

    [ObservableProperty]
    private string _themeToggleToolTip = "切换为暗色钛灰主题 (Dark Mode)";

    public bool HasTasks => Tasks.Count > 0;
    public bool IsCustomResolutionSelected => SelectedResolution == ResolutionPreset.Custom;
    public bool CanGoServerParent => !string.IsNullOrWhiteSpace(ServerParentPath);
    public bool CanGoSambaParent => SambaParentShare != null;
    public bool CanImportCurrentSambaFolder => SelectedSambaServer != null && !string.IsNullOrWhiteSpace(SambaCurrentShare);
    public string SambaBreadcrumbText => SelectedSambaServer == null
        ? "未选择 Samba 服务器"
        : string.IsNullOrWhiteSpace(SambaCurrentShare)
            ? $"smb://{SelectedSambaServer.Host} (共享根目录列表)"
            : string.IsNullOrWhiteSpace(SambaCurrentPath)
                ? $"smb://{SelectedSambaServer.Host}/{SambaCurrentShare}"
                : $"smb://{SelectedSambaServer.Host}/{SambaCurrentShare}/{SambaCurrentPath}";

    public IReadOnlyList<VideoCodecType> AvailableCodecs { get; } = new[]
    {
        VideoCodecType.HEVC,
        VideoCodecType.H264
    };

    public IReadOnlyList<ContainerFormat> AvailableContainers { get; } = new[]
    {
        ContainerFormat.MP4,
        ContainerFormat.MKV
    };

    public IReadOnlyList<ResolutionPreset> AvailableResolutions { get; } = new[]
    {
        ResolutionPreset.Original,
        ResolutionPreset.P2160_4K,
        ResolutionPreset.P1440_2K,
        ResolutionPreset.P1080_FHD,
        ResolutionPreset.P720_HD,
        ResolutionPreset.Custom
    };

    public MainViewModel(
        ITranscodeBackend backend,
        IPlatformFileActions fileActions,
        IAppSettingsService settingsService,
        IThemeService? themeService = null,
        bool autoInitialize = true,
        IServerEndpointStore? serverEndpointStore = null,
        IAppUpdateService? appUpdateService = null)
    {
        _backend = backend;
        _fileActions = fileActions;
        _settingsService = settingsService;
        _themeService = themeService;
        _serverEndpointStore = serverEndpointStore;
        _appUpdateService = appUpdateService ?? new AppUpdateService();
        AppCurrentVersionText = $"v{_appUpdateService.CurrentVersion}";

        _backend.QueueSnapshotReceived += OnQueueSnapshotReceived;
        _backend.TaskUpdated += OnTaskUpdated;
        _backend.EngineStatusUpdated += OnEngineStatusUpdated;
        _backend.LogAdded += OnLogAdded;

        LoadThemeSettings();
        LoadServerEndpoints();
        UpdateEstimatedBitrate();

        if (autoInitialize)
        {
            _ = InitializeAsync();
        }
    }

    public async Task InitializeAsync()
    {
        try
        {
            await InitializeCoreAsync();
        }
        catch (Exception ex)
        {
            RunOnUiThread(() =>
            {
                ServerManagerStatus = $"初始化失败：{ex.Message}";
                StatusSummary = "启动异常，请检查服务器配置或网络连接";
            });
        }
    }

    private async Task InitializeCoreAsync()
    {
        if (_backend is IRemoteEndpointSwitchable switchable && !switchable.HasConfiguredServer)
        {
            if (ActiveServerEndpoint != null && !string.IsNullOrWhiteSpace(ActiveServerEndpoint.Url))
            {
                await switchable.SwitchBaseUrlAsync(ActiveServerEndpoint.Url);
                OnPropertyChanged(nameof(Capabilities));
                OnPropertyChanged(nameof(CanBrowseOutputDirectory));
                OnPropertyChanged(nameof(CurrentServerDisplay));
                OnPropertyChanged(nameof(IsLocalEngineActive));
            }
            else if (!switchable.CanSwitchToLocal)
            {
                IsServerManagerOpen = true;
                ServerManagerStatus = "请先添加并保存服务器地址（例如 http://10.0.0.4:8080）";
                return;
            }
        }

        // Prioritize initial queue & cached engine status so first render completes cleanly without waiting for logs or SignalR
        var queueTask = _backend.GetQueueSnapshotAsync();
        var statusTask = Capabilities.SupportsServerDirectoryBrowser
            ? _backend.GetEngineStatusAsync()
            : _backend.AutoDetectFFmpegAsync();

        var snapshot = await queueTask;
        ApplyQueueSnapshot(snapshot);

        var status = await statusTask;
        ApplyEngineStatus(status);

        if (Capabilities.SupportsAppUpdate)
        {
            _ = CheckAppUpdateAsync();
        }

        if (Capabilities.SupportsServerDirectoryBrowser && !status.IsFFmpegAvailable && !status.IsDownloadingFFmpeg)
        {
            _ = AutoDetectFFmpegAsync();
        }

        _ = InitializeDeferredAsync();
    }

    private async Task CheckAppUpdateAsync()
    {
        try
        {
            var info = await _appUpdateService.CheckAsync(Capabilities.AppUpdatePlatform);
            if (info == null) return;

            RunOnUiThread(() =>
            {
                AppLatestVersionText = $"v{info.LatestVersion}";
                _appDownloadUrl = info.DownloadUrl;
                _appReleaseUrl = info.ReleaseUrl;
                ShowAppUpdateBanner = true;
            });
        }
        catch
        {
            // Update checks are best-effort and must never break app startup.
        }
    }

    private async Task InitializeDeferredAsync()
    {
        try
        {
            await _backend.EnsureRealtimeConnectedAsync();
            var logs = await _backend.GetLogsAsync();
            RunOnUiThread(() => SetLogs(logs));
        }
        catch
        {
            // Deferred background sync is best-effort
        }
    }

    private void OnQueueSnapshotReceived(QueueSnapshotDto snapshot) => RunOnUiThread(() => ApplyQueueSnapshot(snapshot));
    private void OnTaskUpdated(TranscodeTaskDto dto) => RunOnUiThread(() => ApplyTaskDto(dto));
    private void OnEngineStatusUpdated(EngineStatusDto status) => RunOnUiThread(() => ApplyEngineStatus(status));
    private void OnLogAdded(LogEntryDto entry) => RunOnUiThread(() => AppendLog(entry));

    private static void RunOnUiThread(Action action)
    {
        void InvokeSafely()
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"UI callback failed: {ex}");
            }
        }

        if (Application.Current == null || Dispatcher.UIThread.CheckAccess())
        {
            InvokeSafely();
        }
        else
        {
            Dispatcher.UIThread.Post(InvokeSafely);
        }
    }

    private void ApplyEngineStatus(EngineStatusDto status)
    {
        if (!string.IsNullOrWhiteSpace(status.PlatformRid))
        {
            PlatformBadgeText = $"CORE .NET 10 · {status.PlatformRid.ToUpperInvariant()}";
        }

        if (status.HardwareOptions.Count > 0)
        {
            var prevVendor = SelectedHardware?.Vendor;
            var prevDeviceId = SelectedHardware?.DeviceId;
            bool shouldUpdateList = HardwareOptions.Count == 0
                || HardwareOptions.Count != status.HardwareOptions.Count
                || !HardwareOptions.Select(h => (h.Vendor, h.DeviceId, h.DisplayName))
                    .SequenceEqual(status.HardwareOptions.Select(h => (h.Vendor, h.DeviceId, h.DisplayName)));

            if (shouldUpdateList)
            {
                HardwareOptions = new ObservableCollection<HardwareOption>(status.HardwareOptions);
                HardwareOption? matched = prevVendor != null
                    ? HardwareOptions.FirstOrDefault(x => x.Vendor == prevVendor && string.Equals(x.DeviceId, prevDeviceId, StringComparison.OrdinalIgnoreCase))
                    : null;
                SelectedHardware = matched ?? HardwareOptions.FirstOrDefault(x => x.IsDefault) ?? HardwareOptions.FirstOrDefault();
            }

            if (!string.IsNullOrWhiteSpace(status.HardwareStatusSummary))
            {
                GpuStatusText = status.HardwareStatusSummary;
            }
            IsGpuActive = status.RecommendedVendor != HardwareVendor.CPU;
        }

        IsFFmpegAvailable = status.IsFFmpegAvailable;
        FfmpegLocation = status.FfmpegLocation ?? "未检测到 FFmpeg";
        FfmpegVersion = status.FfmpegVersion;
        IsDownloadingFFmpeg = status.IsDownloadingFFmpeg;
        FfmpegDownloadProgress = status.DownloadProgress;
        FfmpegDownloadStatus = status.DownloadStatus;

        if (status.HasUpdate && !string.IsNullOrWhiteSpace(status.LatestVersion))
        {
            LatestVersion = status.LatestVersion;
            HasUpdate = true;
            ShowUpdateBanner = true;
        }

        if (IsDownloadingFFmpeg)
        {
            FfmpegStatusColor = IsDarkTheme ? "#FBBF24" : "#D97706";
            FfmpegStatusBadge = $"部署中 ({FfmpegDownloadProgress:F0}%)";
        }
        else if (IsFFmpegAvailable)
        {
            FfmpegStatusColor = IsDarkTheme ? "#34D399" : "#10B981";
            FfmpegStatusBadge = !string.IsNullOrWhiteSpace(FfmpegVersion) ? $"就绪 ({FfmpegVersion})" : "已就绪";
        }
        else
        {
            FfmpegStatusColor = IsDarkTheme ? "#FBBF24" : "#D97706";
            FfmpegStatusBadge = "下载中...";
        }
    }

    private void ApplyQueueSnapshot(QueueSnapshotDto snapshot)
    {
        IsRunning = snapshot.IsRunning;
        IsAllPaused = snapshot.IsAllPaused;
        GlobalProgress = snapshot.GlobalProgress;
        GlobalSpeed = snapshot.GlobalSpeed;
        IsImportingFiles = snapshot.IsImporting;
        ImportProgress = snapshot.ImportProgress;
        ImportStatusText = snapshot.ImportStatusText ?? string.Empty;
        BatchStartedAt = snapshot.BatchStartedAt;
        BatchCompletedAt = snapshot.BatchCompletedAt;
        BatchElapsedSeconds = snapshot.BatchElapsedSeconds;
        if (snapshot.MaxConcurrentTasks > 0)
        {
            int clampedConcurrency = Math.Clamp(snapshot.MaxConcurrentTasks, 1, 8);
            if (MaxConcurrentTasks != clampedConcurrency)
            {
                _suppressConcurrencySync = true;
                try
                {
                    MaxConcurrentTasks = clampedConcurrency;
                }
                finally
                {
                    _suppressConcurrencySync = false;
                }
                SaveCurrentSettings();
            }
        }
        if (!string.IsNullOrWhiteSpace(snapshot.StatusSummary))
        {
            StatusSummary = snapshot.StatusSummary;
        }

        var incomingIds = snapshot.Tasks.Select(t => t.Id).ToHashSet();

        for (int i = Tasks.Count - 1; i >= 0; i--)
        {
            if (!incomingIds.Contains(Tasks[i].Id))
            {
                Tasks[i].RemoveRequested -= OnTaskRemoveRequested;
                Tasks[i].PropertyChanged -= OnTaskPropertyChanged;
                _tasksById.Remove(Tasks[i].Id);
                Tasks.RemoveAt(i);
            }
        }

        for (int targetIdx = 0; targetIdx < snapshot.Tasks.Count; targetIdx++)
        {
            var dto = snapshot.Tasks[targetIdx];
            if (_tasksById.TryGetValue(dto.Id, out var existing))
            {
                existing.ApplyDto(dto);
                existing.IsDarkTheme = IsDarkTheme;
                int currentIdx = Tasks.IndexOf(existing);
                if (currentIdx >= 0 && currentIdx != targetIdx)
                {
                    Tasks.Move(currentIdx, targetIdx);
                }
            }
            else
            {
                var vm = new TaskItemViewModel(dto, _backend, _fileActions, Capabilities)
                {
                    IsDarkTheme = IsDarkTheme
                };
                vm.RemoveRequested += OnTaskRemoveRequested;
                vm.PropertyChanged += OnTaskPropertyChanged;
                _tasksById[dto.Id] = vm;
                if (targetIdx < Tasks.Count)
                {
                    Tasks.Insert(targetIdx, vm);
                }
                else
                {
                    Tasks.Add(vm);
                }
            }
        }

        _totalProgressSum = Tasks.Sum(t => t.Progress);
        RebuildFilteredTasks();
        OnPropertyChanged(nameof(HasTasks));
        OnPropertyChanged(nameof(HasProcessedTasks));
        SyncTaskSelectionState();
        NotifyTotalSizesChanged();
        NotifyActiveProcessingTaskIfChanged();
    }

    public event Action<TaskItemViewModel>? ActiveProcessingTaskChanged;
    private string? _lastAutoScrolledTaskId;

    private void NotifyActiveProcessingTaskIfChanged()
    {
        if (!IsRunning)
        {
            _lastAutoScrolledTaskId = null;
            return;
        }

        var active = FilteredTasks.FirstOrDefault(t => t.Status == ConversionTaskStatus.Processing);
        if (active != null && !string.Equals(active.Id, _lastAutoScrolledTaskId, StringComparison.Ordinal))
        {
            _lastAutoScrolledTaskId = active.Id;
            ActiveProcessingTaskChanged?.Invoke(active);
        }
    }

    private static bool MatchesStatusFilter(TaskItemViewModel task, string filter) => filter switch
    {
        "就绪" => task.Status == ConversionTaskStatus.Ready,
        "转换中" => task.Status == ConversionTaskStatus.Processing,
        "已暂停" => task.Status == ConversionTaskStatus.Paused,
        "已完成" => task.Status == ConversionTaskStatus.Completed,
        "已跳过" => task.Status == ConversionTaskStatus.Skipped,
        "失败" => task.Status == ConversionTaskStatus.Failed,
        "已取消" => task.Status == ConversionTaskStatus.Cancelled,
        _ => true
    };

    private void RebuildFilteredTasks()
    {
        var items = string.IsNullOrEmpty(SelectedStatusFilter) || SelectedStatusFilter == "全部"
            ? Tasks.ToList()
            : Tasks.Where(t => MatchesStatusFilter(t, SelectedStatusFilter)).ToList();

        FilteredTasks = new ObservableCollection<TaskItemViewModel>(items);
        OnPropertyChanged(nameof(HasFilteredTasks));
    }

    private void ApplyTaskDto(TranscodeTaskDto dto)
    {
        bool sizeOrStatusChanged = false;
        if (_tasksById.TryGetValue(dto.Id, out var existing))
        {
            double oldProgress = existing.Progress;
            sizeOrStatusChanged = existing.Status != dto.Status || existing.OutputSizeBytes != dto.OutputSizeBytes;
            existing.ApplyDto(dto);
            existing.IsDarkTheme = IsDarkTheme;
            _totalProgressSum = Math.Max(0, _totalProgressSum - oldProgress + existing.Progress);
        }
        if (Tasks.Count > 0)
        {
            GlobalProgress = Math.Clamp(_totalProgressSum / Tasks.Count, 0, 100);
        }
        GlobalSpeed = dto.Speed;
        if (IsRunning && BatchStartedAt != null)
        {
            BatchElapsedSeconds = Math.Max(BatchElapsedSeconds, (DateTimeOffset.Now - BatchStartedAt.Value).TotalSeconds);
        }
        if (sizeOrStatusChanged)
        {
            OnPropertyChanged(nameof(HasProcessedTasks));
            if (!string.Equals(SelectedStatusFilter, "全部", StringComparison.Ordinal))
            {
                RebuildFilteredTasks();
                SyncTaskSelectionState();
            }
            if (dto.Status == ConversionTaskStatus.Processing)
            {
                NotifyActiveProcessingTaskIfChanged();
            }
        }
    }

    public long TotalSourceSizeBytes => Tasks.Sum(t => Math.Max(0L, t.FileInfo.FileSizeBytes));
    public long CompletedSourceSizeBytes => Tasks.Where(t => t.HasOutputSize).Sum(t => Math.Max(0L, t.FileInfo.FileSizeBytes));
    public long TotalOutputSizeBytes => Tasks.Where(t => t.HasOutputSize).Sum(t => t.OutputSizeBytes);
    public bool HasCompletedOutputSize => Tasks.Any(t => t.HasOutputSize);

    public string TotalSourceSizeText => VideoFileInfo.FormatByteSize(TotalSourceSizeBytes);
    public string TotalOutputSizeText => HasCompletedOutputSize ? VideoFileInfo.FormatByteSize(TotalOutputSizeBytes) : "--";

    public string TotalSavingsBadgeText
    {
        get
        {
            if (!HasCompletedOutputSize) return string.Empty;
            long completedSource = CompletedSourceSizeBytes;
            long delta = completedSource - TotalOutputSizeBytes;
            double pct = completedSource > 0 ? Math.Abs((double)delta / completedSource * 100.0) : 0;
            return delta >= 0
                ? $"已节省 {VideoFileInfo.FormatByteSize(delta)} (-{pct:F0}%)"
                : $"增加 {VideoFileInfo.FormatByteSize(Math.Abs(delta))} (+{pct:F0}%)";
        }
    }

    public string TotalSizeCountNote
    {
        get
        {
            if (Tasks.Count == 0) return string.Empty;
            int completedCount = Tasks.Count(t => t.HasOutputSize);
            if (completedCount == 0) return "尚未有已完成的输出文件";
            if (completedCount < Tasks.Count)
            {
                return $"已统计 {completedCount} / {Tasks.Count} 个已完成文件 (对应原体积 {VideoFileInfo.FormatByteSize(CompletedSourceSizeBytes)})";
            }
            return $"全部 {Tasks.Count} 个文件已完成转换";
        }
    }

    private void NotifyTotalSizesChanged()
    {
        OnPropertyChanged(nameof(TotalSourceSizeBytes));
        OnPropertyChanged(nameof(CompletedSourceSizeBytes));
        OnPropertyChanged(nameof(TotalOutputSizeBytes));
        OnPropertyChanged(nameof(HasCompletedOutputSize));
        OnPropertyChanged(nameof(TotalSourceSizeText));
        OnPropertyChanged(nameof(TotalOutputSizeText));
        OnPropertyChanged(nameof(TotalSavingsBadgeText));
        OnPropertyChanged(nameof(TotalSizeCountNote));
    }

    private void LoadThemeSettings()
    {
        var settings = _settingsService.LoadSettings();
        bool isDark = string.Equals(settings.Theme, "Dark", StringComparison.OrdinalIgnoreCase);
        ApplyTheme(isDark, save: false);

        SaveToSourceDirectory = settings.SaveToSourceDirectory;
        DeleteSourceAfterConversion = settings.DeleteSourceAfterConversion;
        OutputDirectory = settings.OutputDirectory ?? string.Empty;
        OutputSuffix = ConversionProfile.NormalizeOutputSuffix(settings.OutputSuffix);
        MergeVideos = settings.MergeVideos;
        _suppressConcurrencySync = true;
        try
        {
            MaxConcurrentTasks = Math.Clamp(settings.MaxConcurrentTasks, 1, 8);
        }
        finally
        {
            _suppressConcurrencySync = false;
        }
        OutputDirectoryPlaceholder = SaveToSourceDirectory
            ? "保存在各个视频源文件同级目录 (保持子文件夹结构)"
            : "请输入或浏览自定义输出目录";
    }

    [RelayCommand]
    public void ToggleTheme()
    {
        ApplyTheme(!IsDarkTheme, save: true);
    }

    public void ApplyTheme(bool isDark, bool save)
    {
        IsDarkTheme = isDark;
        ThemeIcon = isDark ? "☀️" : "🌙";
        ThemeText = isDark ? "浅色" : "深色";
        ThemeToggleToolTip = isDark ? "切换为明亮科技主题 (Light Mode)" : "切换为暗色钛灰主题 (Dark Mode)";

        _themeService?.ApplyTheme(isDark);
        if (Application.Current != null)
        {
            Application.Current.RequestedThemeVariant = isDark ? ThemeVariant.Dark : ThemeVariant.Light;
        }

        if (IsFFmpegAvailable)
        {
            FfmpegStatusColor = isDark ? "#34D399" : "#10B981";
        }
        else if (IsDownloadingFFmpeg)
        {
            FfmpegStatusColor = isDark ? "#FBBF24" : "#D97706";
        }

        foreach (var task in Tasks)
        {
            task.IsDarkTheme = isDark;
        }

        if (save)
        {
            SaveCurrentSettings();
        }
    }

    public void SaveCurrentSettings()
    {
        var existing = _settingsService.LoadSettings();
        _settingsService.SaveSettings(new AppSettings
        {
            Theme = IsDarkTheme ? "Dark" : "Light",
            SaveToSourceDirectory = SaveToSourceDirectory,
            DeleteSourceAfterConversion = DeleteSourceAfterConversion,
            OutputDirectory = OutputDirectory,
            OutputSuffix = ConversionProfile.NormalizeOutputSuffix(OutputSuffix),
            MergeVideos = MergeVideos,
            MaxConcurrentTasks = Math.Clamp(MaxConcurrentTasks, 1, 8),
            SambaServers = existing.SambaServers ?? new List<SambaServerConfig>()
        });
    }

    private ConversionProfile BuildCurrentProfile() => new()
    {
        Codec = SelectedCodec,
        Container = SelectedContainer,
        Resolution = SelectedResolution,
        CustomLongEdge = CustomLongEdge,
        Acceleration = SelectedHardware?.Vendor ?? HardwareVendor.Auto,
        HardwareDeviceId = SelectedHardware?.DeviceId,
        Quality = QualityValue,
        CopyAudio = CopyAudio,
        OutputDirectory = SaveToSourceDirectory || string.IsNullOrWhiteSpace(OutputDirectory) ? null : OutputDirectory,
        OutputSuffix = ConversionProfile.NormalizeOutputSuffix(OutputSuffix),
        SkipIfSourceBitrateLower = SkipIfSourceBitrateLower,
        MergeVideos = MergeVideos
    };

    partial void OnSaveToSourceDirectoryChanged(bool value)
    {
        OutputDirectoryPlaceholder = value
            ? "保存在各个视频源文件同级目录 (保持子文件夹结构)"
            : "请输入或浏览自定义输出目录";

        if (value)
        {
            OutputDirectory = string.Empty;
        }

        _ = _backend.RefreshPendingTasksAsync(BuildCurrentProfile(), SaveToSourceDirectory, OutputDirectory);
        SaveCurrentSettings();
    }

    partial void OnOutputDirectoryChanged(string value)
    {
        if (!string.IsNullOrWhiteSpace(value) && SaveToSourceDirectory)
        {
            SaveToSourceDirectory = false;
        }
        else
        {
            _ = _backend.RefreshPendingTasksAsync(BuildCurrentProfile(), SaveToSourceDirectory, OutputDirectory);
            SaveCurrentSettings();
        }
    }

    partial void OnDeleteSourceAfterConversionChanged(bool value) => SaveCurrentSettings();
    partial void OnMergeVideosChanged(bool value) => SaveCurrentSettings();

    partial void OnOutputSuffixChanged(string value)
    {
        SaveCurrentSettings();
        _ = _backend.RefreshPendingTasksAsync(BuildCurrentProfile(), SaveToSourceDirectory, OutputDirectory);
    }

    partial void OnMaxConcurrentTasksChanged(int value)
    {
        int clamped = Math.Clamp(value, 1, 8);
        if (clamped != value)
        {
            MaxConcurrentTasks = clamped;
            return;
        }

        if (_suppressConcurrencySync) return;

        SaveCurrentSettings();
        _ = _backend.SetMaxConcurrentTasksAsync(clamped);
    }

    partial void OnSelectedContainerChanged(ContainerFormat value)
    {
        _ = _backend.RefreshPendingTasksAsync(BuildCurrentProfile(), SaveToSourceDirectory, OutputDirectory);
    }

    [RelayCommand]
    public void UseSourceDirectory()
    {
        OutputDirectory = string.Empty;
        SaveToSourceDirectory = true;
    }

    partial void OnQualityValueChanged(int value) => UpdateEstimatedBitrate();
    partial void OnSelectedCodecChanged(VideoCodecType value) => UpdateEstimatedBitrate();

    partial void OnSelectedResolutionChanged(ResolutionPreset value)
    {
        OnPropertyChanged(nameof(IsCustomResolutionSelected));
        UpdateEstimatedBitrate();
        _ = _backend.RefreshPendingTasksAsync(BuildCurrentProfile(), SaveToSourceDirectory, OutputDirectory);
    }

    partial void OnCustomLongEdgeChanged(int value)
    {
        if (SelectedResolution == ResolutionPreset.Custom)
        {
            UpdateEstimatedBitrate();
            _ = _backend.RefreshPendingTasksAsync(BuildCurrentProfile(), SaveToSourceDirectory, OutputDirectory);
        }
    }

    [RelayCommand]
    public void SetQualityPreset(string valueStr)
    {
        if (int.TryParse(valueStr, out int val))
        {
            QualityValue = Math.Clamp(val, 16, 36);
        }
    }

    public void UpdateEstimatedBitrate()
    {
        int crf = QualityValue;
        var (minKbps, maxKbps) = BitrateEstimator.EstimateRangeKbps(BuildCurrentProfile());

        EstimatedBitrate = maxKbps >= 1000
            ? $"{minKbps / 1000.0:F1} ~ {maxKbps / 1000.0:F1} Mbps"
            : $"{minKbps:F0} ~ {maxKbps:F0} kbps";

        if (crf <= 18)
        {
            QualityTierName = "超高画质 / 视觉无损";
            QualityAdvice = "母带级高码率，细节极致纯净";
        }
        else if (crf <= 21)
        {
            QualityTierName = "优质高保真";
            QualityAdvice = "细节极为丰富，适合影视收藏";
        }
        else if (crf <= 27)
        {
            QualityTierName = "平衡推荐 (2Mbps 黄金档)";
            QualityAdvice = "画质与体积的最佳黄金平衡";
        }
        else if (crf <= 29)
        {
            QualityTierName = "高效压缩";
            QualityAdvice = "体积大幅削减，适合网络分享";
        }
        else if (crf <= 31)
        {
            QualityTierName = "轻量节约";
            QualityAdvice = "超低占用，适合网盘备份存储";
        }
        else
        {
            QualityTierName = "极限微缩";
            QualityAdvice = "极致精简体积，适合低带宽传输";
        }
    }

    partial void OnSelectedHardwareChanged(HardwareOption? value)
    {
        if (value == null) return;
        IsGpuActive = value.Vendor != HardwareVendor.CPU && (value.Vendor == HardwareVendor.Auto || value.IsEncodeSupported);
        if (value.Vendor == HardwareVendor.Auto)
        {
            GpuStatusText = string.IsNullOrWhiteSpace(value.Description) ? "智能自适应加速引擎" : value.Description;
        }
        else if (!value.IsEncodeSupported && value.IsDetected)
        {
            GpuStatusText = $"警告: {value.DisplayName}";
        }
        else
        {
            GpuStatusText = $"已选定: {value.DisplayName}";
        }
    }

    [RelayCommand]
    public void DismissUpdateBanner() => ShowUpdateBanner = false;

    [RelayCommand]
    public void DismissAppUpdateBanner() => ShowAppUpdateBanner = false;

    [RelayCommand]
    public void DownloadAppUpdate()
    {
        string url = _appDownloadUrl ?? _appReleaseUrl ?? AppReleasePageUrl;
        _fileActions.OpenUrl(url);
        ShowAppUpdateBanner = false;
    }

    [RelayCommand]
    public async Task UpgradeFFmpegAsync()
    {
        ShowUpdateBanner = false;
        var status = await _backend.UpgradeFFmpegAsync();
        ApplyEngineStatus(status);
    }

    [RelayCommand]
    public async Task AutoDetectFFmpegAsync()
    {
        var status = await _backend.AutoDetectFFmpegAsync();
        ApplyEngineStatus(status);
    }

    [RelayCommand]
    public async Task PickFilesAsync()
    {
        var picked = await _fileActions.PickVideoFilesAsync();
        if (picked.Count == 0) return;

        var localPaths = picked.Where(f => !string.IsNullOrWhiteSpace(f.LocalPath)).Select(f => f.LocalPath!).ToList();
        if (localPaths.Count > 0 && Capabilities.SupportsLocalFilePaths)
        {
            await AddVideoFilesAsync(localPaths);
            return;
        }

        // Browser WASM upload path (Mode C)
        await RunCancellableImportAsync(
            ct =>
            {
                var progress = new Progress<double>(p => UploadProgress = p);
                return _backend.AddUploadedFilesAsync(picked, BuildCurrentProfile(), SaveToSourceDirectory, OutputDirectory, progress, ct);
            },
            $"正在上传 {picked.Count} 个视频到转码服务器...",
            isUpload: true);
    }

    [RelayCommand]
    public async Task PickFolderAsync()
    {
        if (!Capabilities.SupportsFolderPicker) return;
        var folders = await _fileActions.PickLocalFoldersAsync();
        if (folders.Count > 0)
        {
            await AddVideoFilesAsync(folders);
        }
    }

    [RelayCommand]
    public async Task PickOutputFolderAsync()
    {
        if (Capabilities.SupportsFolderPicker)
        {
            var dir = await _fileActions.PickOutputDirectoryAsync();
            if (!string.IsNullOrWhiteSpace(dir))
            {
                OutputDirectory = dir;
                SaveToSourceDirectory = false;
            }
            return;
        }

        if (Capabilities.SupportsServerDirectoryBrowser)
        {
            IsPickingServerOutputDirectory = true;
            IsServerBrowserOpen = true;
            string? initialPath = !string.IsNullOrWhiteSpace(OutputDirectory)
                ? OutputDirectory
                : (string.IsNullOrWhiteSpace(ServerCurrentPath) ? null : ServerCurrentPath);
            await LoadServerDirectoryAsync(initialPath, forceRefresh: false);
        }
    }

    [RelayCommand]
    public async Task PickCustomFFmpegAsync()
    {
        if (!Capabilities.SupportsCustomFFmpegPicker) return;
        var path = await _fileActions.PickFFmpegExecutableAsync();
        if (!string.IsNullOrWhiteSpace(path))
        {
            await SetCustomFFmpegPathAsync(path);
        }
    }

    public async Task SetCustomFFmpegPathAsync(string path)
    {
        var status = await _backend.SetCustomFFmpegPathAsync(path);
        ApplyEngineStatus(status);
    }

    public Task AddVideoFilesAsync(IEnumerable<string> paths)
        => RunCancellableImportAsync(
            ct => _backend.AddLocalPathsAsync(paths, BuildCurrentProfile(), SaveToSourceDirectory, OutputDirectory, ct),
            "正在扫描文件夹中的视频文件...");

    // ================= MODE C: SERVER DIRECTORY BROWSER =================
    [RelayCommand]
    public async Task OpenServerBrowserAsync()
    {
        IsPickingServerOutputDirectory = false;
        IsServerBrowserOpen = true;
        if (ServerEntries.Count == 0 || string.IsNullOrWhiteSpace(ServerCurrentPath))
        {
            await LoadServerDirectoryAsync(string.IsNullOrWhiteSpace(ServerCurrentPath) ? null : ServerCurrentPath, forceRefresh: false);
        }
    }

    [RelayCommand]
    public void CloseServerBrowser()
    {
        IsPickingServerOutputDirectory = false;
        IsServerBrowserOpen = false;
    }

    [RelayCommand]
    public void ConfirmServerOutputDirectory()
    {
        string target = PreviewServerOutputDirectory;
        if (string.IsNullOrWhiteSpace(target)) return;

        OutputDirectory = target;
        SaveToSourceDirectory = false;
        IsPickingServerOutputDirectory = false;
        IsServerBrowserOpen = false;
    }

    [RelayCommand]
    public Task NavigateServerDirectoryAsync(string? path)
        => LoadServerDirectoryAsync(path, forceRefresh: false);

    [RelayCommand]
    public Task RefreshServerDirectoryAsync()
        => LoadServerDirectoryAsync(string.IsNullOrWhiteSpace(ServerCurrentPath) ? null : ServerCurrentPath, forceRefresh: true);

    private async Task LoadServerDirectoryAsync(string? path, bool forceRefresh)
    {
        IsServerLoading = true;
        try
        {
            var listing = await _backend.BrowseServerDirectoryAsync(path, forceRefresh);
            ServerCurrentPath = listing.CurrentPath;
            ServerParentPath = listing.ParentPath;
            OnPropertyChanged(nameof(CanGoServerParent));

            ServerRootPaths = new ObservableCollection<string>(listing.RootPaths);
            ServerEntries = new ObservableCollection<ServerBrowserEntryViewModel>(
                listing.Entries.Select(e => new ServerBrowserEntryViewModel(e)));
            AttachSelectionListeners(
                ServerEntries,
                static e => true,
                static e => e.IsSelected,
                SyncServerSelectAllState);
            SyncServerSelectAllState();
        }
        finally
        {
            IsServerLoading = false;
        }
    }

    partial void OnIsAllServerEntriesSelectedChanged(bool value)
    {
        if (_isSyncingSelectAll) return;
        ApplySelectAllState(
            ServerEntries,
            static e => true,
            (e, v) => e.IsSelected = v,
            value,
            SyncServerSelectAllState);
    }

    private void SyncServerSelectAllState()
    {
        _isSyncingSelectAll = true;
        try
        {
            IsAllServerEntriesSelected = ServerEntries.Count > 0 && ServerEntries.All(e => e.IsSelected);
            OnPropertyChanged(nameof(ServerSelectionSummary));
            OnPropertyChanged(nameof(PreviewServerOutputDirectory));
        }
        finally
        {
            _isSyncingSelectAll = false;
        }
    }

    [RelayCommand]
    public async Task NavigateServerParentAsync()
    {
        if (!string.IsNullOrWhiteSpace(ServerParentPath))
        {
            await LoadServerDirectoryAsync(ServerParentPath, forceRefresh: false);
        }
    }

    [RelayCommand]
    public async Task OpenServerEntryAsync(ServerBrowserEntryViewModel? entry)
    {
        if (entry == null) return;
        if (entry.IsDirectory)
        {
            await LoadServerDirectoryAsync(entry.FullPath, forceRefresh: false);
        }
        else
        {
            entry.IsSelected = !entry.IsSelected;
        }
    }

    [RelayCommand]
    public async Task AddSelectedServerEntriesAsync()
    {
        var selected = ServerEntries.Where(e => e.IsSelected).Select(e => e.FullPath).ToList();
        if (selected.Count == 0 && !string.IsNullOrWhiteSpace(ServerCurrentPath))
        {
            // If user selected nothing explicitly, ignore
            return;
        }

        IsServerBrowserOpen = false;
        await RunCancellableImportAsync(
            ct => _backend.AddServerPathsAsync(selected, BuildCurrentProfile(), SaveToSourceDirectory, OutputDirectory, ct),
            $"正在扫描所选 {selected.Count} 个条目并读取视频信息...");
    }

    [RelayCommand]
    public async Task ImportCurrentServerFolderAsync()
    {
        if (string.IsNullOrWhiteSpace(ServerCurrentPath)) return;
        IsServerBrowserOpen = false;
        await RunCancellableImportAsync(
            ct => _backend.AddServerPathsAsync(new[] { ServerCurrentPath }, BuildCurrentProfile(), SaveToSourceDirectory, OutputDirectory, ct),
            $"正在递归扫描目录 {ServerCurrentPath}...");
    }

    // ================= MULTI-SERVER SAMBA MANAGER & BROWSER =================
    [RelayCommand]
    public async Task OpenSambaBrowserAsync()
    {
        IsSambaBrowserOpen = true;
        if (SambaServers.Count == 0)
        {
            await LoadSambaServersAsync();
        }
        if (SambaServers.Count == 0)
        {
            StartNewSambaServer();
        }
        else if (SelectedSambaServer == null)
        {
            await SelectSambaServerAsync(SambaServers[0]);
        }
    }

    [RelayCommand]
    public void CloseSambaBrowser() => IsSambaBrowserOpen = false;

    public async Task LoadSambaServersAsync()
    {
        var servers = await _backend.GetSambaServersAsync();
        string? prevId = SelectedSambaServer?.Id;
        SambaServers = new ObservableCollection<SambaServerConfig>(servers);
        if (!string.IsNullOrEmpty(prevId))
        {
            SelectedSambaServer = SambaServers.FirstOrDefault(s => s.Id == prevId);
        }
    }

    [RelayCommand]
    public void StartNewSambaServer()
    {
        SambaEditingId = string.Empty;
        SambaEditName = string.Empty;
        SambaEditHost = string.Empty;
        SambaEditPort = 445;
        SambaEditShareName = string.Empty;
        SambaEditBasePath = string.Empty;
        SambaEditUsername = string.Empty;
        SambaEditPassword = string.Empty;
        SambaEditDomain = string.Empty;
        IsSambaEditorOpen = true;
        SambaStatusMessage = "请填写 Samba 服务器信息（共享名留空可自动浏览全部共享目录）";
    }

    [RelayCommand]
    public void EditSambaServer(SambaServerConfig? server)
    {
        if (server == null) return;
        SambaEditingId = server.Id;
        SambaEditName = server.Name;
        SambaEditHost = server.Host;
        SambaEditPort = server.Port <= 0 ? 445 : server.Port;
        SambaEditShareName = server.ShareName;
        SambaEditBasePath = server.BasePath;
        SambaEditUsername = server.Username;
        SambaEditPassword = server.Password;
        SambaEditDomain = server.Domain;
        IsSambaEditorOpen = true;
        SambaStatusMessage = $"正在编辑服务器: {server.Name}";
    }

    [RelayCommand]
    public void CancelSambaEdit() => IsSambaEditorOpen = false;

    private SambaServerConfig BuildEditedSambaConfig() => new()
    {
        Id = string.IsNullOrWhiteSpace(SambaEditingId) ? Guid.NewGuid().ToString("N") : SambaEditingId,
        Name = string.IsNullOrWhiteSpace(SambaEditName) ? SambaEditHost.Trim() : SambaEditName.Trim(),
        Host = SambaEditHost.Trim(),
        Port = SambaEditPort <= 0 ? 445 : SambaEditPort,
        ShareName = SambaEditShareName.Trim(),
        BasePath = SambaEditBasePath.Trim(),
        Username = SambaEditUsername.Trim(),
        Password = SambaEditPassword,
        Domain = SambaEditDomain.Trim()
    };

    [RelayCommand]
    public async Task TestSambaServerAsync()
    {
        var cfg = BuildEditedSambaConfig();
        if (string.IsNullOrWhiteSpace(cfg.Host))
        {
            SambaStatusMessage = "请先填写主机地址 / IP";
            return;
        }

        IsSambaLoading = true;
        SambaStatusMessage = $"正在测试连接 {cfg.Host}...";
        try
        {
            var result = await _backend.TestSambaConnectionAsync(cfg);
            SambaStatusMessage = result.Message;
        }
        catch (Exception ex)
        {
            SambaStatusMessage = $"连接测试失败: {ex.Message}";
        }
        finally
        {
            IsSambaLoading = false;
        }
    }

    [RelayCommand]
    public async Task SaveSambaServerAsync()
    {
        var cfg = BuildEditedSambaConfig();
        if (string.IsNullOrWhiteSpace(cfg.Host))
        {
            SambaStatusMessage = "请先填写主机地址 / IP";
            return;
        }

        IsSambaLoading = true;
        try
        {
            var saved = await _backend.SaveSambaServerAsync(cfg);
            await LoadSambaServersAsync();
            IsSambaEditorOpen = false;
            await SelectSambaServerAsync(SambaServers.FirstOrDefault(s => s.Id == saved.Id) ?? saved);
        }
        catch (Exception ex)
        {
            SambaStatusMessage = $"保存失败: {ex.Message}";
        }
        finally
        {
            IsSambaLoading = false;
        }
    }

    [RelayCommand]
    public async Task DeleteSambaServerAsync(SambaServerConfig? server)
    {
        if (server == null) return;
        await _backend.DeleteSambaServerAsync(server.Id);
        if (SelectedSambaServer?.Id == server.Id)
        {
            SelectedSambaServer = null;
            SambaEntries.Clear();
            SambaCurrentShare = string.Empty;
            SambaCurrentPath = string.Empty;
            OnPropertyChanged(nameof(SambaBreadcrumbText));
            OnPropertyChanged(nameof(CanImportCurrentSambaFolder));
        }
        await LoadSambaServersAsync();
        SambaStatusMessage = $"已移除服务器: {server.Name}";
    }

    [RelayCommand]
    public async Task SelectSambaServerAsync(SambaServerConfig? server)
    {
        if (server == null) return;
        SelectedSambaServer = server;
        IsSambaEditorOpen = false;
        await NavigateSambaDirectoryAsync(server.Id, server.ShareName, server.BasePath);
    }

    [RelayCommand]
    public async Task RefreshSambaDirectoryAsync()
    {
        if (SelectedSambaServer == null) return;
        await NavigateSambaDirectoryAsync(SelectedSambaServer.Id, SambaCurrentShare, SambaCurrentPath, forceRefresh: true);
    }

    public async Task NavigateSambaDirectoryAsync(string serverId, string? shareName, string? relativePath, bool forceRefresh = false)
    {
        IsSambaLoading = true;
        SambaStatusMessage = "正在读取 Samba 共享目录...";
        try
        {
            var listing = await _backend.BrowseSambaDirectoryAsync(serverId, shareName, relativePath, forceRefresh);
            SambaCurrentShare = listing.ShareName;
            SambaCurrentPath = listing.CurrentPath;
            SambaParentShare = listing.ParentShareName;
            SambaParentPath = listing.ParentPath;
            SambaEntries = new ObservableCollection<SambaBrowserEntryViewModel>(
                listing.Entries.Select(e => new SambaBrowserEntryViewModel(e)));
            AttachSelectionListeners(
                SambaEntries,
                static e => e.CanSelect,
                static e => e.IsSelected,
                SyncSambaSelectAllState);
            SyncSambaSelectAllState();

            OnPropertyChanged(nameof(CanGoSambaParent));
            OnPropertyChanged(nameof(CanImportCurrentSambaFolder));
            OnPropertyChanged(nameof(SambaBreadcrumbText));
            OnPropertyChanged(nameof(HasSelectableSambaEntries));
            SambaStatusMessage = $"已加载 {SambaEntries.Count} 个条目";
        }
        catch (Exception ex)
        {
            SambaEntries.Clear();
            SyncSambaSelectAllState();
            OnPropertyChanged(nameof(HasSelectableSambaEntries));
            SambaStatusMessage = $"读取失败: {ex.Message}";
        }
        finally
        {
            IsSambaLoading = false;
        }
    }

    partial void OnIsAllSambaEntriesSelectedChanged(bool value)
    {
        if (_isSyncingSelectAll) return;
        ApplySelectAllState(
            SambaEntries,
            static e => e.CanSelect,
            (e, v) => e.IsSelected = v,
            value,
            SyncSambaSelectAllState);
    }

    private void SyncSambaSelectAllState()
    {
        _isSyncingSelectAll = true;
        try
        {
            var selectable = SambaEntries.Where(e => e.CanSelect).ToList();
            IsAllSambaEntriesSelected = selectable.Count > 0 && selectable.All(e => e.IsSelected);
            OnPropertyChanged(nameof(SambaSelectionSummary));
        }
        finally
        {
            _isSyncingSelectAll = false;
        }
    }

    private void AttachSelectionListeners<T>(
        IEnumerable<T> items,
        Func<T, bool> canSelect,
        Func<T, bool> isSelected,
        Action syncAction) where T : System.ComponentModel.INotifyPropertyChanged
    {
        foreach (var item in items)
        {
            if (!canSelect(item)) continue;
            item.PropertyChanged += (_, args) =>
            {
                if (!_isSyncingSelectAll && string.Equals(args.PropertyName, "IsSelected", StringComparison.Ordinal))
                {
                    syncAction();
                }
            };
        }
    }

    private void ApplySelectAllState<T>(
        IEnumerable<T> items,
        Func<T, bool> canSelect,
        Action<T, bool> setSelected,
        bool value,
        Action syncAction)
    {
        _isSyncingSelectAll = true;
        try
        {
            foreach (var item in items)
            {
                if (canSelect(item))
                {
                    setSelected(item, value);
                }
            }
        }
        finally
        {
            _isSyncingSelectAll = false;
        }
        syncAction();
    }

    [RelayCommand]
    public async Task NavigateSambaParentAsync()
    {
        if (SelectedSambaServer == null || SambaParentShare == null) return;
        await NavigateSambaDirectoryAsync(SelectedSambaServer.Id, SambaParentShare, SambaParentPath);
    }

    [RelayCommand]
    public async Task OpenSambaEntryAsync(SambaBrowserEntryViewModel? entry)
    {
        if (entry == null || SelectedSambaServer == null) return;
        if (entry.IsDirectory || entry.IsShare)
        {
            await NavigateSambaDirectoryAsync(SelectedSambaServer.Id, entry.ShareName, entry.RelativePath);
        }
        else
        {
            entry.IsSelected = !entry.IsSelected;
        }
    }

    [RelayCommand]
    public async Task AddSelectedSambaEntriesAsync()
    {
        if (SelectedSambaServer == null) return;
        var selected = SambaEntries.Where(e => e.IsSelected && e.CanSelect).ToList();
        if (selected.Count == 0)
        {
            SambaStatusMessage = "请先勾选要添加的视频文件或文件夹";
            return;
        }

        string share = string.IsNullOrWhiteSpace(SambaCurrentShare) ? selected[0].ShareName : SambaCurrentShare;
        IsSambaBrowserOpen = false;
        IsSambaLoading = true;
        SambaStatusMessage = $"正在扫描所选 {selected.Count} 个 Samba 条目...";
        try
        {
            await RunCancellableImportAsync(
                ct => _backend.AddSambaPathsAsync(new AddSambaPathsRequest
                {
                    ServerId = SelectedSambaServer.Id,
                    ShareName = share,
                    Paths = selected.Select(s => s.RelativePath).ToList(),
                    Profile = BuildCurrentProfile(),
                    SaveToSourceDirectory = SaveToSourceDirectory,
                    OutputDirectory = OutputDirectory
                }, ct),
                SambaStatusMessage,
                onError: ex => SambaStatusMessage = $"添加失败: {ex.Message}");
        }
        finally
        {
            IsSambaLoading = false;
        }
    }

    [RelayCommand]
    public async Task ImportCurrentSambaFolderAsync()
    {
        if (SelectedSambaServer == null || string.IsNullOrWhiteSpace(SambaCurrentShare)) return;
        IsSambaBrowserOpen = false;
        IsSambaLoading = true;
        SambaStatusMessage = "正在递归扫描当前 Samba 目录中的视频文件...";
        try
        {
            await RunCancellableImportAsync(
                ct => _backend.AddSambaPathsAsync(new AddSambaPathsRequest
                {
                    ServerId = SelectedSambaServer.Id,
                    ShareName = SambaCurrentShare,
                    Paths = new List<string> { SambaCurrentPath },
                    Profile = BuildCurrentProfile(),
                    SaveToSourceDirectory = SaveToSourceDirectory,
                    OutputDirectory = OutputDirectory
                }, ct),
                SambaStatusMessage,
                onError: ex => SambaStatusMessage = $"导入失败: {ex.Message}");
        }
        finally
        {
            IsSambaLoading = false;
        }
    }

    [RelayCommand]
    public async Task CancelImportAsync()
    {
        try { _importCts?.Cancel(); } catch { }
        IsImportingFiles = false;
        IsUploadingFiles = false;
        ImportProgress = 0;
        ImportStatusText = string.Empty;
        StatusSummary = "正在取消文件导入...";
        try
        {
            await _backend.CancelImportAsync();
        }
        catch { }
    }

    // ================= SERVER ENDPOINT MANAGER (ANDROID / REMOTE) =================

    [ObservableProperty]
    private bool _isServerManagerOpen;

    [ObservableProperty]
    private ObservableCollection<ServerEndpointConfig> _serverEndpoints = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CurrentServerDisplay))]
    private ServerEndpointConfig? _activeServerEndpoint;

    [ObservableProperty]
    private string _serverEditingId = string.Empty;

    [ObservableProperty]
    private string _serverEditName = string.Empty;

    [ObservableProperty]
    private string _serverEditUrl = string.Empty;

    [ObservableProperty]
    private string _serverManagerStatus = "添加局域网或远程服务器地址（如 http://10.0.0.4:8080）";

    [ObservableProperty]
    private bool _isTestingServer;

    public bool HasServerEndpoints => ServerEndpoints.Count > 0;
    public bool CanSwitchToLocal => _backend is IRemoteEndpointSwitchable s && s.CanSwitchToLocal;
    public bool IsLocalEngineActive => _backend is IRemoteEndpointSwitchable s && s.CanSwitchToLocal && !s.HasConfiguredServer;

    public string CurrentServerDisplay
    {
        get
        {
            if (ActiveServerEndpoint != null && !string.IsNullOrWhiteSpace(ActiveServerEndpoint.DisplayTitle))
                return ActiveServerEndpoint.DisplayTitle;
            if (_backend is IRemoteEndpointSwitchable switchable)
            {
                if (switchable.HasConfiguredServer)
                    return switchable.CurrentBaseUrl;
                if (switchable.CanSwitchToLocal)
                    return "本机引擎";
            }
            return "未配置服务器";
        }
    }

    private void LoadServerEndpoints()
    {
        if (_serverEndpointStore == null) return;
        try
        {
            var list = _serverEndpointStore.LoadEndpoints().ToList();
            ServerEndpoints = new ObservableCollection<ServerEndpointConfig>(list);
            string? activeId = _serverEndpointStore.GetActiveEndpointId();
            if (string.Equals(activeId, "__local__", StringComparison.Ordinal) && CanSwitchToLocal)
            {
                ActiveServerEndpoint = null;
            }
            else
            {
                ActiveServerEndpoint = list.FirstOrDefault(e => e.Id == activeId)
                                       ?? (CanSwitchToLocal ? null : list.FirstOrDefault(e => e.IsDefault) ?? list.FirstOrDefault());
            }
            OnPropertyChanged(nameof(HasServerEndpoints));
            OnPropertyChanged(nameof(CurrentServerDisplay));
            OnPropertyChanged(nameof(IsLocalEngineActive));
        }
        catch { }
    }

    private void PersistServerEndpoints()
    {
        if (_serverEndpointStore == null) return;
        _serverEndpointStore.SaveEndpoints(ServerEndpoints.ToList());
        _serverEndpointStore.SaveActiveEndpointId(ActiveServerEndpoint?.Id ?? (CanSwitchToLocal ? "__local__" : null));
        OnPropertyChanged(nameof(HasServerEndpoints));
        OnPropertyChanged(nameof(CurrentServerDisplay));
        OnPropertyChanged(nameof(IsLocalEngineActive));
    }

    [RelayCommand]
    public void OpenServerManager()
    {
        LoadServerEndpoints();
        if (ActiveServerEndpoint != null && string.IsNullOrWhiteSpace(ServerEditUrl))
        {
            ServerEditingId = ActiveServerEndpoint.Id;
            ServerEditName = ActiveServerEndpoint.Name;
            ServerEditUrl = ActiveServerEndpoint.Url;
        }
        IsServerManagerOpen = true;
    }

    [RelayCommand]
    public void CloseServerManager()
    {
        IsServerManagerOpen = false;
    }

    [RelayCommand]
    public void NewServerEndpoint()
    {
        ServerEditingId = string.Empty;
        ServerEditName = string.Empty;
        ServerEditUrl = "http://";
        ServerManagerStatus = "输入服务器名称和地址，可先测试连通性后保存";
    }

    [RelayCommand]
    public void EditServerEndpoint(ServerEndpointConfig? endpoint)
    {
        if (endpoint == null) return;
        ServerEditingId = endpoint.Id;
        ServerEditName = endpoint.Name;
        ServerEditUrl = endpoint.Url;
        ServerManagerStatus = $"正在编辑：{endpoint.DisplayTitle}";
    }

    [RelayCommand]
    public async Task TestServerEndpointAsync()
    {
        if (_backend is not IRemoteEndpointSwitchable switchable) return;
        string normalized = ServerEndpointConfig.NormalizeUrl(ServerEditUrl);
        if (string.IsNullOrWhiteSpace(normalized))
        {
            ServerManagerStatus = "请输入有效的服务器地址，例如 http://10.0.0.4:8080";
            return;
        }

        IsTestingServer = true;
        ServerManagerStatus = $"正在测试连接 {normalized} ...";
        try
        {
            var status = await switchable.TestEndpointAsync(normalized);
            string hw = string.IsNullOrWhiteSpace(status.HardwareStatusSummary) ? "已响应" : status.HardwareStatusSummary;
            ServerManagerStatus = $"连接成功：{hw}（FFmpeg {(status.IsFFmpegAvailable ? status.FfmpegVersion : "未就绪")}）";
        }
        catch (Exception ex)
        {
            ServerManagerStatus = $"连接失败：{ex.Message}";
        }
        finally
        {
            IsTestingServer = false;
        }
    }

    [RelayCommand]
    public async Task SaveAndConnectServerEndpointAsync()
    {
        string normalized = ServerEndpointConfig.NormalizeUrl(ServerEditUrl);
        if (string.IsNullOrWhiteSpace(normalized) || !Uri.TryCreate(normalized, UriKind.Absolute, out _))
        {
            ServerManagerStatus = "地址格式无效，请输入如 http://10.0.0.4:8080";
            return;
        }

        string name = string.IsNullOrWhiteSpace(ServerEditName)
            ? normalized.Replace("http://", "", StringComparison.OrdinalIgnoreCase).Replace("https://", "", StringComparison.OrdinalIgnoreCase)
            : ServerEditName.Trim();

        ServerEndpointConfig target;
        var existing = !string.IsNullOrWhiteSpace(ServerEditingId)
            ? ServerEndpoints.FirstOrDefault(e => e.Id == ServerEditingId)
            : null;

        if (existing != null)
        {
            existing.Name = name;
            existing.Url = normalized;
            target = existing;
            int idx = ServerEndpoints.IndexOf(existing);
            if (idx >= 0) ServerEndpoints[idx] = existing;
        }
        else
        {
            target = new ServerEndpointConfig
            {
                Id = Guid.NewGuid().ToString("N"),
                Name = name,
                Url = normalized,
                IsDefault = ServerEndpoints.Count == 0
            };
            ServerEndpoints.Add(target);
            ServerEditingId = target.Id;
        }

        PersistServerEndpoints();
        await ConnectServerEndpointAsync(target);
    }

    [RelayCommand]
    public async Task ConnectServerEndpointAsync(ServerEndpointConfig? endpoint)
    {
        if (endpoint == null) return;
        if (_backend is not IRemoteEndpointSwitchable switchable) return;

        IsTestingServer = true;
        ServerManagerStatus = $"正在切换到 {endpoint.DisplayTitle} ...";
        try
        {
            await switchable.SwitchBaseUrlAsync(endpoint.Url);
            ActiveServerEndpoint = endpoint;
            PersistServerEndpoints();
            OnPropertyChanged(nameof(Capabilities));
            OnPropertyChanged(nameof(CanBrowseOutputDirectory));
            OnPropertyChanged(nameof(IsLocalEngineActive));
            await InitializeAsync();
            ServerManagerStatus = $"已连接：{endpoint.DisplayTitle}";
            IsServerManagerOpen = false;
            StatusSummary = $"当前服务器：{endpoint.DisplayTitle}";
        }
        catch (Exception ex)
        {
            ServerManagerStatus = $"切换连接失败：{ex.Message}";
        }
        finally
        {
            IsTestingServer = false;
        }
    }

    [RelayCommand]
    public async Task SwitchToLocalEngineAsync()
    {
        if (_backend is not IRemoteEndpointSwitchable switchable || !switchable.CanSwitchToLocal) return;

        IsTestingServer = true;
        ServerManagerStatus = "正在切换回本机引擎...";
        try
        {
            await switchable.SwitchToLocalAsync();
            ActiveServerEndpoint = null;
            PersistServerEndpoints();
            OnPropertyChanged(nameof(Capabilities));
            OnPropertyChanged(nameof(CanBrowseOutputDirectory));
            OnPropertyChanged(nameof(IsLocalEngineActive));
            await InitializeAsync();
            ServerManagerStatus = "已切换至本机引擎";
            IsServerManagerOpen = false;
            StatusSummary = "当前模式：本机引擎";
        }
        catch (Exception ex)
        {
            ServerManagerStatus = $"切换本机引擎失败：{ex.Message}";
        }
        finally
        {
            IsTestingServer = false;
        }
    }

    [RelayCommand]
    public void DeleteServerEndpoint(ServerEndpointConfig? endpoint)
    {
        if (endpoint == null) return;
        ServerEndpoints.Remove(endpoint);
        if (ActiveServerEndpoint?.Id == endpoint.Id)
        {
            ActiveServerEndpoint = ServerEndpoints.FirstOrDefault();
        }
        if (ServerEditingId == endpoint.Id)
        {
            ServerEditingId = string.Empty;
            ServerEditName = string.Empty;
            ServerEditUrl = string.Empty;
        }
        PersistServerEndpoints();
        ServerManagerStatus = "已删除服务器配置";
    }

    private async Task RunCancellableImportAsync(
        Func<CancellationToken, Task<QueueSnapshotDto>> action,
        string initialStatus,
        bool isUpload = false,
        Action<Exception>? onError = null)
    {
        var cts = new CancellationTokenSource();
        var prev = Interlocked.Exchange(ref _importCts, cts);
        try { prev?.Cancel(); } catch { }

        if (isUpload)
        {
            IsUploadingFiles = true;
            UploadProgress = 0;
            StatusSummary = initialStatus;
        }
        else
        {
            IsImportingFiles = true;
            ImportProgress = 0;
            ImportStatusText = initialStatus;
        }

        try
        {
            var snapshot = await action(cts.Token);
            await FinalizeImportedSnapshotAsync(snapshot);
        }
        catch (OperationCanceledException)
        {
            StatusSummary = isUpload ? "已取消上传" : "已取消文件导入";
        }
        catch (Exception ex) when (onError != null)
        {
            onError(ex);
            StatusSummary = ex.Message;
        }
        finally
        {
            if (ReferenceEquals(_importCts, cts))
            {
                _importCts = null;
            }
            cts.Dispose();
            IsImportingFiles = false;
            IsUploadingFiles = false;
        }
    }

    private void OnTaskRemoveRequested(TaskItemViewModel task)
    {
        task.RemoveRequested -= OnTaskRemoveRequested;
        task.PropertyChanged -= OnTaskPropertyChanged;
        _tasksById.Remove(task.Id);
        Tasks.Remove(task);
        _totalProgressSum = Math.Max(0, _totalProgressSum - task.Progress);
        RebuildFilteredTasks();
        OnPropertyChanged(nameof(HasTasks));
        OnPropertyChanged(nameof(HasProcessedTasks));
        SyncTaskSelectionState();
        NotifyTotalSizesChanged();
    }

    [RelayCommand]
    public void InvertTaskSelection()
    {
        if (FilteredTasks.Count == 0) return;

        _isSyncingSelectAll = true;
        try
        {
            foreach (var task in FilteredTasks)
            {
                task.IsSelected = !task.IsSelected;
            }
        }
        finally
        {
            _isSyncingSelectAll = false;
        }
        SyncTaskSelectionState();
    }

    [RelayCommand]
    public async Task RemoveSelectedTasksAsync()
    {
        var selectedIds = FilteredTasks.Where(t => t.IsSelected).Select(t => t.Id).ToList();
        if (selectedIds.Count == 0) return;

        var snapshot = await _backend.RemoveTasksAsync(selectedIds);
        ApplyQueueSnapshot(snapshot);
    }

    [RelayCommand]
    public async Task SortByColumnAsync(string column)
    {
        if (string.IsNullOrWhiteSpace(column)) return;
        if (string.Equals(SortColumn, column, StringComparison.Ordinal))
        {
            SortAscending = !SortAscending;
        }
        else
        {
            SortColumn = column;
            SortAscending = true;
        }

        await ApplyCurrentSortAsync();
    }

    private async Task ApplyCurrentSortAsync()
    {
        if (string.IsNullOrWhiteSpace(SortColumn) || Tasks.Count == 0) return;

        IOrderedEnumerable<TaskItemViewModel> ordered = SortColumn switch
        {
            "Status" => SortAscending
                ? Tasks.OrderBy(t => (int)t.Status)
                : Tasks.OrderByDescending(t => (int)t.Status),
            "FileName" => SortAscending
                ? Tasks.OrderBy(t => t.FileName, StringComparer.OrdinalIgnoreCase)
                : Tasks.OrderByDescending(t => t.FileName, StringComparer.OrdinalIgnoreCase),
            "SourcePath" => SortAscending
                ? Tasks.OrderBy(t => t.SourcePath, StringComparer.OrdinalIgnoreCase)
                : Tasks.OrderByDescending(t => t.SourcePath, StringComparer.OrdinalIgnoreCase),
            "Size" => SortAscending
                ? Tasks.OrderBy(t => t.FileInfo.FileSizeBytes)
                : Tasks.OrderByDescending(t => t.FileInfo.FileSizeBytes),
            "Bitrate" => SortAscending
                ? Tasks.OrderBy(t => t.FileInfo.EffectiveBitrateKbps)
                : Tasks.OrderByDescending(t => t.FileInfo.EffectiveBitrateKbps),
            "OutputSize" => SortAscending
                ? Tasks.OrderBy(t => t.HasOutputSize ? t.OutputSizeBytes : long.MaxValue)
                : Tasks.OrderByDescending(t => t.HasOutputSize ? t.OutputSizeBytes : -1L),
            "Resolution" => SortAscending
                ? Tasks.OrderBy(t => t.FileInfo.Width * 100000L + t.FileInfo.Height)
                : Tasks.OrderByDescending(t => t.FileInfo.Width * 100000L + t.FileInfo.Height),
            "Progress" => SortAscending
                ? Tasks.OrderBy(t => t.Progress)
                : Tasks.OrderByDescending(t => t.Progress),
            _ => Tasks.OrderBy(t => t.FileName, StringComparer.OrdinalIgnoreCase)
        };

        var sortedList = ordered.ToList();
        for (int i = 0; i < sortedList.Count; i++)
        {
            int cur = Tasks.IndexOf(sortedList[i]);
            if (cur >= 0 && cur != i)
            {
                Tasks.Move(cur, i);
            }
        }

        string colLabel = SortColumn switch
        {
            "Status" => "状态",
            "FileName" => "文件名",
            "SourcePath" => "路径",
            "Size" => "源文件大小",
            "Bitrate" => "原始码率",
            "OutputSize" => "输出大小",
            "Resolution" => "分辨率/规格",
            "Progress" => "进度",
            _ => SortColumn
        };
        string dirLabel = SortAscending ? "升序 ↑" : "降序 ↓";
        SortHintText = $"当前排序: {colLabel} ({dirLabel}) · 将严格按此顺序依次转码";

        RebuildFilteredTasks();
        var ids = sortedList.Select(t => t.Id).ToList();
        await _backend.ReorderTasksAsync(ids);
    }

    private async Task FinalizeImportedSnapshotAsync(QueueSnapshotDto snapshot)
    {
        ApplyQueueSnapshot(snapshot);
        if (!string.IsNullOrWhiteSpace(SortColumn))
        {
            await ApplyCurrentSortAsync();
        }
    }

    [RelayCommand]
    public async Task StartAllAsync()
    {
        await _backend.StartAllAsync(new StartQueueRequest
        {
            Profile = BuildCurrentProfile(),
            DeleteSourceAfterConversion = DeleteSourceAfterConversion,
            SaveToSourceDirectory = SaveToSourceDirectory,
            OutputDirectory = OutputDirectory,
            TaskOrderIds = Tasks.Select(t => t.Id).ToList(),
            MaxConcurrentTasks = Math.Clamp(MaxConcurrentTasks, 1, 8)
        });
    }

    [RelayCommand]
    public Task PauseAllAsync() => _backend.PauseAllAsync();

    [RelayCommand]
    public Task ResumeAllAsync() => _backend.ResumeAllAsync();

    [RelayCommand]
    public Task CancelAllAsync() => _backend.CancelAllAsync();

    [RelayCommand]
    public Task ClearCompletedAsync() => _backend.ClearCompletedAsync();

    [RelayCommand]
    public void RequestClearAll()
    {
        if (Tasks.Count == 0) return;

        ClearAllConfirmMessage = IsRunning
            ? $"当前有任务正在转换中！确认清空列表将立即强行终止正在运行的 FFmpeg 转码进程并删除未完成的半成品，清空全部 {Tasks.Count} 个任务吗？（已完成文件和源文件不受影响）"
            : $"确定要清空列表中的全部 {Tasks.Count} 个任务吗？（已完成的输出文件和源文件不会被删除）";
        IsClearAllConfirmOpen = true;
    }

    [RelayCommand]
    public void CancelClearAllConfirm() => IsClearAllConfirmOpen = false;

    [RelayCommand]
    public async Task ConfirmClearAllAsync()
    {
        IsClearAllConfirmOpen = false;
        await _backend.ClearAllAsync();
    }

    [RelayCommand]
    public Task ClearAllAsync() => _backend.ClearAllAsync();

    [RelayCommand]
    public void MinimizeWindow() => WindowController?.Minimize();

    [RelayCommand]
    public void ToggleMaximizeWindow() => WindowController?.ToggleMaximize();

    [RelayCommand]
    public void CloseWindow()
    {
        if (IsRunning)
        {
            _ = CancelAllAsync();
        }
        WindowController?.Close();
    }

    // ================= RUNTIME LOG VIEWER =================
    [RelayCommand]
    public async Task OpenLogViewerAsync()
    {
        IsLogViewerOpen = true;
        await RefreshLogsAsync();
    }

    [RelayCommand]
    public void CloseLogViewer() => IsLogViewerOpen = false;

    [RelayCommand]
    public async Task RefreshLogsAsync()
    {
        var logs = await _backend.GetLogsAsync();
        SetLogs(logs);
    }

    [RelayCommand]
    public async Task ClearLogsAsync()
    {
        await _backend.ClearLogsAsync();
        var logs = await _backend.GetLogsAsync();
        SetLogs(logs);
    }

    [RelayCommand]
    public async Task DownloadLogsAsync()
    {
        if (CanDownloadLogs)
        {
            await _fileActions.OpenOrDownloadOutputAsync("__logs__", string.Empty);
        }
    }

    private readonly object _logUiLock = new();

    private void SetLogs(IReadOnlyList<LogEntryDto> logs)
    {
        lock (_logUiLock)
        {
            LogEntries = new ObservableCollection<LogEntryViewModel>(
                logs.Reverse().Select(l => new LogEntryViewModel(l)));
            RebuildFilteredLogsLocked();
        }
    }

    private void AppendLog(LogEntryDto entry)
    {
        lock (_logUiLock)
        {
            LogEntries.Insert(0, new LogEntryViewModel(entry));
            while (LogEntries.Count > 500)
            {
                LogEntries.RemoveAt(LogEntries.Count - 1);
            }
            RebuildFilteredLogsLocked();
        }
    }

    private void RebuildFilteredLogs()
    {
        lock (_logUiLock)
        {
            RebuildFilteredLogsLocked();
        }
    }

    private void RebuildFilteredLogsLocked()
    {
        LogErrorCount = LogEntries.Count(l => l.IsErrorOrWarning);
        IEnumerable<LogEntryViewModel> view = ShowErrorsOnly
            ? LogEntries.Where(l => l.IsErrorOrWarning)
            : LogEntries;
        FilteredLogEntries = new ObservableCollection<LogEntryViewModel>(view.ToList());
        OnPropertyChanged(nameof(HasLogErrors));
    }

    public static string GetResolutionDescription(ResolutionPreset preset, int custom) => preset switch
    {
        ResolutionPreset.Original => "保持原始尺寸",
        ResolutionPreset.P2160_4K => "最长边 4K (3840px)",
        ResolutionPreset.P1440_2K => "最长边 2K (2560px)",
        ResolutionPreset.P1080_FHD => "最长边 1080P (1920px)",
        ResolutionPreset.P720_HD => "最长边 720P (1280px)",
        ResolutionPreset.Custom => $"最长边 {custom}px",
        _ => "保持原始"
    };
}
