using System;
using System.IO;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VideoConverter.Models;
using VideoConverter.Services;

namespace VideoConverter.ViewModels;

public partial class TaskItemViewModel : ObservableObject
{
    private readonly ITranscodeBackend? _backend;
    private readonly IPlatformFileActions? _fileActions;
    private readonly PlatformCapabilities _capabilities;

    public string Id { get; }
    public string SourcePath { get; }
    public string OutputPath { get; set; }
    public string FileName { get; }

    [ObservableProperty]
    private VideoFileInfo _fileInfo;

    [ObservableProperty]
    private ConversionTaskStatus _status = ConversionTaskStatus.Ready;

    [ObservableProperty]
    private bool _isSelected;

    [ObservableProperty]
    private double _progress;

    [ObservableProperty]
    private double _fps;

    [ObservableProperty]
    private string _speed = "0.0x";

    [ObservableProperty]
    private TimeSpan _currentTime = TimeSpan.Zero;

    [ObservableProperty]
    private string _eta = "--:--";

    [ObservableProperty]
    private string _errorMessage = string.Empty;

    [ObservableProperty]
    private string _targetResolution = "保持原始";

    [ObservableProperty]
    private string _codecSummary = "HEVC / MP4";

    [ObservableProperty]
    private string _engineBadge = "硬件加速就绪";

    [ObservableProperty]
    private string _engineColorHex = "#10B981";

    [ObservableProperty]
    private bool _isDarkTheme;

    [ObservableProperty]
    private bool _sourceDeleted;

    [ObservableProperty]
    private bool _canDownload;

    [ObservableProperty]
    private long _outputSizeBytes;

    [ObservableProperty]
    private DateTimeOffset? _startedAt;

    [ObservableProperty]
    private DateTimeOffset? _completedAt;

    [ObservableProperty]
    private double _elapsedSeconds;

    partial void OnSourceDeletedChanged(bool value) => OnPropertyChanged(nameof(StatusBadgeText));
    partial void OnIsDarkThemeChanged(bool value) => OnPropertyChanged(nameof(StatusColorHex));
    partial void OnCanDownloadChanged(bool value)
    {
        OnPropertyChanged(nameof(CanOpenFolder));
        OnPropertyChanged(nameof(CanDownloadOutput));
    }

    partial void OnOutputSizeBytesChanged(long value)
    {
        OnPropertyChanged(nameof(HasOutputSize));
        OnPropertyChanged(nameof(HasTiming));
        OnPropertyChanged(nameof(HasError));
        OnPropertyChanged(nameof(OutputSizeDisplay));
        OnPropertyChanged(nameof(OutputSizeTableText));
    }

    partial void OnStartedAtChanged(DateTimeOffset? value) => NotifyTimingChanged();
    partial void OnCompletedAtChanged(DateTimeOffset? value) => NotifyTimingChanged();
    partial void OnElapsedSecondsChanged(double value) => NotifyTimingChanged();

    private void NotifyTimingChanged()
    {
        OnPropertyChanged(nameof(HasTiming));
        OnPropertyChanged(nameof(StartedAtText));
        OnPropertyChanged(nameof(CompletedAtText));
        OnPropertyChanged(nameof(ElapsedTimeText));
        OnPropertyChanged(nameof(TimingCompactText));
    }

    public bool HasTiming => StartedAt != null && Status != ConversionTaskStatus.Skipped;
    public string StartedAtText => StartedAt?.ToLocalTime().ToString("HH:mm:ss") ?? "--";
    public string CompletedAtText => CompletedAt?.ToLocalTime().ToString("HH:mm:ss") ?? "--";
    public string ElapsedTimeText => ElapsedSeconds <= 0 && StartedAt == null ? "--" : FormatElapsedSeconds(ElapsedSeconds);
    public string TimingCompactText => StartedAt == null
        ? string.Empty
        : CompletedAt != null
            ? $"开始 {StartedAtText} · 完成 {CompletedAtText} · 耗时 {ElapsedTimeText}"
            : $"开始 {StartedAtText} · 已用 {ElapsedTimeText}";

    public static string FormatElapsedSeconds(double seconds)
    {
        var ts = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return ts.TotalHours >= 1 ? ts.ToString(@"hh\:mm\:ss") : ts.ToString(@"mm\:ss");
    }

    partial void OnErrorMessageChanged(string value) => OnPropertyChanged(nameof(HasError));

    partial void OnFileInfoChanged(VideoFileInfo value)
    {
        OnPropertyChanged(nameof(DurationFormatted));
        OnPropertyChanged(nameof(OutputSizeDisplay));
        OnPropertyChanged(nameof(OutputSizeTableText));
    }

    public bool CanPause => Status == ConversionTaskStatus.Processing;
    public bool CanResume => Status == ConversionTaskStatus.Paused;
    public bool CanCancel => Status == ConversionTaskStatus.Processing || Status == ConversionTaskStatus.Paused;
    public bool CanOpenFolder => _capabilities.SupportsLocalFolderOpen && Status == ConversionTaskStatus.Completed && File.Exists(OutputPath);
    public bool CanDownloadOutput => _capabilities.SupportsDownloadOutput && Status == ConversionTaskStatus.Completed && CanDownload;
    public bool HasOutputSize => Status == ConversionTaskStatus.Completed && OutputSizeBytes > 0;
    public bool HasError => Status != ConversionTaskStatus.Skipped && !string.IsNullOrWhiteSpace(ErrorMessage);
    public string DurationFormatted
    {
        get
        {
            if (FileInfo.Duration <= TimeSpan.Zero) return "--:--";
            return FileInfo.Duration.TotalHours >= 1
                ? FileInfo.Duration.ToString(@"hh\:mm\:ss")
                : FileInfo.Duration.ToString(@"mm\:ss");
        }
    }
    public string OutputSizeTableText => HasOutputSize ? OutputSizeDisplay.Replace("输出: ", string.Empty) : "--";
    public string OutputSizeDisplay
    {
        get
        {
            if (OutputSizeBytes <= 0) return string.Empty;
            string sizeStr = VideoFileInfo.FormatByteSize(OutputSizeBytes);
            if (FileInfo.FileSizeBytes > 0)
            {
                double diffPct = (1.0 - (double)OutputSizeBytes / FileInfo.FileSizeBytes) * 100.0;
                return diffPct >= 0
                    ? $"输出: {sizeStr} (-{diffPct:F0}%)"
                    : $"输出: {sizeStr} (+{Math.Abs(diffPct):F0}%)";
            }
            return $"输出: {sizeStr}";
        }
    }

    public event Action<TaskItemViewModel>? RemoveRequested;

    public TaskItemViewModel(
        TranscodeTaskDto dto,
        ITranscodeBackend? backend,
        IPlatformFileActions? fileActions,
        PlatformCapabilities? capabilities = null)
    {
        Id = dto.Id;
        SourcePath = dto.SourcePath;
        OutputPath = dto.OutputPath;
        FileName = string.IsNullOrWhiteSpace(dto.FileName) ? Path.GetFileName(dto.SourcePath) : dto.FileName;
        _fileInfo = dto.FileInfo;
        _backend = backend;
        _fileActions = fileActions;
        _capabilities = capabilities ?? new PlatformCapabilities();

        ApplyDto(dto);
    }

    public TaskItemViewModel(string sourcePath, string outputPath, VideoFileInfo fileInfo)
        : this(new TranscodeTaskDto
        {
            Id = Guid.NewGuid().ToString("N"),
            SourcePath = sourcePath,
            OutputPath = outputPath,
            FileName = Path.GetFileName(sourcePath),
            FileInfo = fileInfo
        }, null, null)
    {
    }

    public void ApplyDto(TranscodeTaskDto dto)
    {
        OutputPath = dto.OutputPath;
        FileInfo = dto.FileInfo;
        Status = dto.Status;
        Progress = dto.Progress;
        Fps = dto.Fps;
        Speed = string.IsNullOrWhiteSpace(dto.Speed) ? "0.0x" : dto.Speed;
        CurrentTime = dto.CurrentTime;
        Eta = string.IsNullOrWhiteSpace(dto.Eta) ? "--:--" : dto.Eta;
        ErrorMessage = dto.ErrorMessage ?? string.Empty;
        TargetResolution = dto.TargetResolution;
        CodecSummary = dto.CodecSummary;
        EngineBadge = dto.EngineBadge;
        EngineColorHex = dto.EngineColorHex;
        SourceDeleted = dto.SourceDeleted;
        CanDownload = dto.CanDownload;
        OutputSizeBytes = dto.OutputSizeBytes;
        StartedAt = dto.StartedAt;
        CompletedAt = dto.CompletedAt;
        ElapsedSeconds = dto.ElapsedSeconds;
    }

    partial void OnStatusChanged(ConversionTaskStatus value)
    {
        OnPropertyChanged(nameof(CanPause));
        OnPropertyChanged(nameof(CanResume));
        OnPropertyChanged(nameof(CanCancel));
        OnPropertyChanged(nameof(CanOpenFolder));
        OnPropertyChanged(nameof(CanDownloadOutput));
        OnPropertyChanged(nameof(HasOutputSize));
        OnPropertyChanged(nameof(HasTiming));
        OnPropertyChanged(nameof(HasError));
        OnPropertyChanged(nameof(OutputSizeDisplay));
        OnPropertyChanged(nameof(OutputSizeTableText));
        OnPropertyChanged(nameof(StatusBadgeText));
        OnPropertyChanged(nameof(StatusColorHex));
    }

    public string StatusBadgeText => Status switch
    {
        ConversionTaskStatus.Ready => "就绪",
        ConversionTaskStatus.Processing => "转换中",
        ConversionTaskStatus.Paused => "已暂停",
        ConversionTaskStatus.Completed => SourceDeleted ? "已完成 (已删原文件)" : "已完成",
        ConversionTaskStatus.Skipped => "已跳过",
        ConversionTaskStatus.Failed => "失败",
        ConversionTaskStatus.Cancelled => "已取消",
        _ => "未知"
    };

    public string StatusColorHex => Status switch
    {
        ConversionTaskStatus.Ready => IsDarkTheme ? "#94A3B8" : "#64748B",
        ConversionTaskStatus.Processing => IsDarkTheme ? "#38BDF8" : "#0284C7",
        ConversionTaskStatus.Paused => IsDarkTheme ? "#FBBF24" : "#D97706",
        ConversionTaskStatus.Completed => IsDarkTheme ? "#34D399" : "#10B981",
        ConversionTaskStatus.Skipped => IsDarkTheme ? "#A78BFA" : "#7C3AED",
        ConversionTaskStatus.Failed => IsDarkTheme ? "#F87171" : "#EF4444",
        ConversionTaskStatus.Cancelled => IsDarkTheme ? "#64748B" : "#94A3B8",
        _ => IsDarkTheme ? "#94A3B8" : "#64748B"
    };

    [RelayCommand]
    public async Task PauseAsync()
    {
        if (_backend != null) await _backend.PauseTaskAsync(Id);
    }

    [RelayCommand]
    public async Task ResumeAsync()
    {
        if (_backend != null) await _backend.ResumeTaskAsync(Id);
    }

    [RelayCommand]
    public async Task CancelAsync()
    {
        if (_backend != null) await _backend.CancelTaskAsync(Id);
        else Status = ConversionTaskStatus.Cancelled;
    }

    [RelayCommand]
    public async Task OpenFolderAsync()
    {
        if (_fileActions != null)
        {
            await _fileActions.OpenOrDownloadOutputAsync(Id, OutputPath);
        }
    }

    [RelayCommand]
    public async Task DownloadOutputAsync()
    {
        if (_fileActions != null)
        {
            await _fileActions.OpenOrDownloadOutputAsync(Id, OutputPath);
        }
    }

    [RelayCommand]
    public async Task RemoveAsync()
    {
        if (_backend != null)
        {
            await _backend.RemoveTaskAsync(Id);
        }
        RemoveRequested?.Invoke(this);
    }

    public void UpdateProgress(TranscodeProgress p)
    {
        Progress = p.Percentage;
        Fps = p.Fps;
        Speed = string.IsNullOrWhiteSpace(p.Speed) ? "0.0x" : p.Speed;
        CurrentTime = p.CurrentTime;

        if (p.Percentage > 0 && p.TotalDuration.TotalSeconds > 0 && p.CurrentTime.TotalSeconds > 0)
        {
            double remainingSeconds = p.TotalDuration.TotalSeconds - p.CurrentTime.TotalSeconds;
            if (remainingSeconds > 0)
            {
                var ts = TimeSpan.FromSeconds(remainingSeconds);
                Eta = ts.Hours > 0 ? $"{ts.Hours:D2}:{ts.Minutes:D2}:{ts.Seconds:D2}" : $"{ts.Minutes:D2}:{ts.Seconds:D2}";
            }
            else
            {
                Eta = "即将完成";
            }
        }
    }
}
