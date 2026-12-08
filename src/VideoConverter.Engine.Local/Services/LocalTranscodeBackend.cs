using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using VideoConverter.Models;

namespace VideoConverter.Services;

public class LocalTranscodeBackend : ITranscodeBackend
{
    private readonly IHardwareDetectionService _hardwareService;
    private readonly IFFmpegService _ffmpegService;
    private readonly IFileDiscoveryService _fileDiscoveryService;
    private readonly IProcessSuspendService _suspendService;
    private readonly IFFmpegUpdateService _updateService;
    private readonly ISambaService _sambaService;
    private readonly IAppSettingsService _settingsService;
    private readonly List<string> _allowedMediaRoots;

    private readonly object _tasksLock = new();
    private readonly List<TranscodeTaskDto> _tasks = new();
    private readonly ConcurrentDictionary<string, Process> _activeProcesses = new();
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _taskCtsMap = new();
    private readonly ConcurrentDictionary<string, ServerDirectoryListing> _serverBrowseCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, SambaDirectoryListing> _sambaBrowseCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, VideoFileInfo> _probeCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly string _probeCachePath;
    private readonly object _probeCacheIoLock = new();
    private readonly string _queueStatePath;
    private readonly object _queuePersistIoLock = new();
    private readonly bool _enableQueuePersistence;
    private byte[]? _cachedQueueSnapshotBytes;
    private long _cachedQueueSnapshotTicks;
    private long _lastQueuePersistTicks;
    private readonly string _logDir;
    private readonly object _logLock = new();
    private readonly List<LogEntryDto> _logs = new();

    private CancellationTokenSource? _queueCts;
    private CancellationTokenSource? _importCts;
    private readonly object _importLock = new();
    private readonly SemaphoreSlim _workerSignal = new(0);
    private int _maxConcurrentTasks = 1;
    private bool _isRunning;
    private bool _isAllPaused;
    private double _globalProgress;
    private string _globalSpeed = "0.0x";
    private string _statusSummary = "等待添加视频文件或文件夹";
    private EngineStatusDto _engineStatus = new();
    private int _isDownloadingFlag;
    private bool _isImporting;
    private double _importProgress;
    private string _importStatusText = string.Empty;
    private DateTimeOffset? _batchStartedAt;
    private DateTimeOffset? _batchCompletedAt;
    private double _batchElapsedSeconds;
    private double _priorBatchElapsedSeconds;
    private Stopwatch? _batchSw;
    private StartQueueRequest? _lastStartRequest;
    private bool _wasRunningOnStartup;
    private volatile bool _isShuttingDown;

    public PlatformCapabilities Capabilities { get; }

    public event Action<QueueSnapshotDto>? QueueSnapshotReceived;
    public event Action<TranscodeTaskDto>? TaskUpdated;
    public event Action<EngineStatusDto>? EngineStatusUpdated;
    public event Action<LogEntryDto>? LogAdded;

    public LocalTranscodeBackend(
        IHardwareDetectionService hardwareService,
        IFFmpegService ffmpegService,
        IFileDiscoveryService fileDiscoveryService,
        IProcessSuspendService suspendService,
        IFFmpegUpdateService updateService,
        PlatformCapabilities? capabilities = null,
        IEnumerable<string>? allowedMediaRoots = null,
        ISambaService? sambaService = null,
        IAppSettingsService? settingsService = null,
        bool enableQueuePersistence = false,
        string? cacheDirectoryOverride = null)
    {
        _hardwareService = hardwareService;
        _ffmpegService = ffmpegService;
        _fileDiscoveryService = fileDiscoveryService;
        _suspendService = suspendService;
        _updateService = updateService;
        _sambaService = sambaService ?? new SambaService(fileDiscoveryService);
        _settingsService = settingsService ?? new AppSettingsService();
        _enableQueuePersistence = enableQueuePersistence;
        _maxConcurrentTasks = Math.Clamp(_settingsService.LoadSettings().MaxConcurrentTasks, 1, 8);

        Capabilities = capabilities ?? new PlatformCapabilities
        {
            SupportsLocalFilePaths = true,
            SupportsFolderPicker = true,
            SupportsLocalFolderOpen = OperatingSystem.IsWindows(),
            SupportsCustomFFmpegPicker = true,
            SupportsBrowserUpload = false,
            SupportsServerDirectoryBrowser = false,
            SupportsDownloadOutput = false,
            SupportsWindowChrome = true,
            SupportsSamba = true,
            PlatformLabel = RuntimeInformation.OSDescription
        };

        _allowedMediaRoots = (allowedMediaRoots ?? GetDefaultMediaRoots())
            .Where(d => !string.IsNullOrWhiteSpace(d))
            .Select(Path.GetFullPath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        string cacheDir = string.IsNullOrWhiteSpace(cacheDirectoryOverride) ? GetCacheDirectory() : cacheDirectoryOverride;
        _probeCachePath = Path.Combine(cacheDir, "probe_cache.json");
        _queueStatePath = Path.Combine(cacheDir, "queue_state.json");
        _logDir = Path.Combine(cacheDir, "logs");
        LoadProbeCache();
        if (_enableQueuePersistence)
        {
            LoadQueueState();
        }
        WriteLog("INFO", "System", "转码引擎后台服务已初始化");
    }

    private static IEnumerable<string> GetDefaultMediaRoots()
    {
        string? envRoots = Environment.GetEnvironmentVariable("VIDEOCONVERTER_MEDIA_ROOTS");
        if (!string.IsNullOrWhiteSpace(envRoots))
        {
            return envRoots.Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        }

        if (OperatingSystem.IsLinux())
        {
            var roots = new List<string>();
            if (Directory.Exists("/data")) roots.Add("/data");
            if (Directory.Exists("/media")) roots.Add("/media");
            if (roots.Count == 0) roots.Add(AppContext.BaseDirectory);
            return roots;
        }

        return new[] { Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), AppContext.BaseDirectory };
    }

    private HardwareDetectionResult DetectHardwareWithCurrentFFmpeg()
    {
        string? ffmpeg = _ffmpegService.FindFFmpeg();
        return _hardwareService is HardwareDetectionService concrete
            ? concrete.DetectHardware(ffmpeg)
            : _hardwareService.DetectHardware();
    }

    public Task<EngineStatusDto> GetEngineStatusAsync(CancellationToken ct = default)
    {
        var hw = DetectHardwareWithCurrentFFmpeg();
        _engineStatus.OperatingSystem = RuntimeInformation.OSDescription;
        _engineStatus.Architecture = RuntimeInformation.OSArchitecture.ToString();
        _engineStatus.PlatformRid = FFmpegService.GetCurrentPlatformRid();
        _engineStatus.HardwareOptions = hw.Options;
        _engineStatus.RecommendedVendor = hw.RecommendedVendor;
        _engineStatus.HardwareStatusSummary = hw.StatusSummary;
        return Task.FromResult(CloneEngineStatus(_engineStatus));
    }

    public async Task<EngineStatusDto> AutoDetectFFmpegAsync(CancellationToken ct = default)
    {
        string? found = _ffmpegService.FindFFmpeg();
        if (found != null && File.Exists(found))
        {
            found = await _updateService.EnsureNativeLibrariesAsync(found, ct);
            _engineStatus.FfmpegLocation = found;
            _engineStatus.IsFFmpegAvailable = true;
            string? version = await _ffmpegService.GetFFmpegVersionAsync(found, ct);
            _engineStatus.FfmpegVersion = !string.IsNullOrWhiteSpace(version) ? $"v{version}" : "已就绪";
        }
        else
        {
            _engineStatus.IsFFmpegAvailable = false;
            _engineStatus.FfmpegLocation = "未检测到 FFmpeg (正在按系统自动下载...)";
            _engineStatus.FfmpegVersion = string.Empty;
        }

        var hw = DetectHardwareWithCurrentFFmpeg();
        _engineStatus.OperatingSystem = RuntimeInformation.OSDescription;
        _engineStatus.Architecture = RuntimeInformation.OSArchitecture.ToString();
        _engineStatus.PlatformRid = FFmpegService.GetCurrentPlatformRid();
        _engineStatus.HardwareOptions = hw.Options;
        _engineStatus.RecommendedVendor = hw.RecommendedVendor;
        _engineStatus.HardwareStatusSummary = hw.StatusSummary;
        NotifyEngineStatus();
        WriteLog("INFO", "Engine", $"环境检测完成: FFmpeg={_engineStatus.FfmpegVersion} ({_engineStatus.FfmpegLocation}) | {hw.StatusSummary}");

        if (_engineStatus.IsFFmpegAvailable)
        {
            _ = CheckForUpdateBackgroundAsync();
        }
        else
        {
            _ = AutoDownloadMissingFFmpegAsync();
        }

        return CloneEngineStatus(_engineStatus);
    }

    public async Task<EngineStatusDto> SetCustomFFmpegPathAsync(string path, CancellationToken ct = default)
    {
        if (File.Exists(path))
        {
            _ffmpegService.CustomFFmpegPath = path;
        }
        return await AutoDetectFFmpegAsync(ct);
    }

    public async Task<EngineStatusDto> UpgradeFFmpegAsync(CancellationToken ct = default)
    {
        await DownloadAndInstallFFmpegInternalAsync("正在按当前系统架构更新 FFmpeg 核心与链接库...", ct);
        return CloneEngineStatus(_engineStatus);
    }

    private async Task AutoDownloadMissingFFmpegAsync()
    {
        var pkg = _updateService.GetPlatformPackageInfo();
        await DownloadAndInstallFFmpegInternalAsync(
            $"未检测到 FFmpeg，正在为 {pkg.PlatformRid} 自动下载转码核心与运行库...",
            CancellationToken.None);
    }

    private async Task DownloadAndInstallFFmpegInternalAsync(string initialStatus, CancellationToken ct)
    {
        if (Interlocked.CompareExchange(ref _isDownloadingFlag, 1, 0) != 0) return;

        var pkg = _updateService.GetPlatformPackageInfo();
        _engineStatus.IsDownloadingFFmpeg = true;
        _engineStatus.DownloadProgress = 0;
        _engineStatus.DownloadStatus = initialStatus;
        NotifyEngineStatus();

        try
        {
            string targetDir = ResolveWritableFFmpegInstallDir(pkg.PlatformRid);
            var progress = new Progress<double>(p =>
            {
                _engineStatus.DownloadProgress = p;
                _engineStatus.DownloadStatus = p >= 92.0
                    ? $"正在解压并配置 {pkg.PlatformRid} 核心与动态链接库... ({p:F0}%)"
                    : $"正在下载 {pkg.PlatformRid} FFmpeg 运行包... ({p:F0}%)";
                NotifyEngineStatus();
            });

            string installedExe = await _updateService.DownloadAndInstallFFmpegAsync(targetDir, progress, ct);
            _ffmpegService.CustomFFmpegPath = installedExe;

            _engineStatus.IsDownloadingFFmpeg = false;
            _engineStatus.DownloadProgress = 100;
            _engineStatus.DownloadStatus = "下载与部署完成";
            await AutoDetectFFmpegAsync(ct);
        }
        catch (Exception ex)
        {
            _engineStatus.IsDownloadingFFmpeg = false;
            _engineStatus.DownloadStatus = $"FFmpeg 自动部署失败: {ex.Message}";
            NotifyEngineStatus();
        }
        finally
        {
            Interlocked.Exchange(ref _isDownloadingFlag, 0);
        }
    }

    private static string ResolveWritableFFmpegInstallDir(string rid)
    {
        string preferred = Path.Combine(AppContext.BaseDirectory, "ffmpeg", rid);
        try
        {
            Directory.CreateDirectory(preferred);
            string probe = Path.Combine(preferred, $".write_{Guid.NewGuid():N}");
            File.WriteAllText(probe, "1");
            File.Delete(probe);
            return preferred;
        }
        catch
        {
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (string.IsNullOrWhiteSpace(appData)) appData = Path.GetTempPath();
            string fallback = Path.Combine(appData, "VideoConverter", "ffmpeg", rid);
            Directory.CreateDirectory(fallback);
            return fallback;
        }
    }

    private async Task CheckForUpdateBackgroundAsync()
    {
        try
        {
            var result = await _updateService.CheckUpdateAsync(_engineStatus.FfmpegVersion);
            if (result.HasUpdate && !string.IsNullOrWhiteSpace(result.LatestVersion))
            {
                _engineStatus.HasUpdate = true;
                _engineStatus.LatestVersion = $"v{result.LatestVersion}";
                NotifyEngineStatus();
            }
        }
        catch { }
    }

    public Task<QueueSnapshotDto> GetQueueSnapshotAsync(CancellationToken ct = default)
    {
        return Task.FromResult(BuildSnapshot());
    }

    public async Task<QueueSnapshotDto> AddLocalPathsAsync(
        IEnumerable<string> paths,
        ConversionProfile profile,
        bool saveToSource,
        string? outputDir,
        CancellationToken ct = default)
    {
        return await AddPathsInternalAsync(paths, profile, saveToSource, outputDir, isUploaded: false, ct);
    }

    public async Task<QueueSnapshotDto> AddServerPathsAsync(
        IEnumerable<string> serverPaths,
        ConversionProfile profile,
        bool saveToSource,
        string? outputDir,
        CancellationToken ct = default)
    {
        var validated = new List<string>();
        foreach (var p in serverPaths)
        {
            if (IsPathWithinAllowedRoots(p))
            {
                validated.Add(Path.GetFullPath(p));
            }
        }
        return await AddPathsInternalAsync(validated, profile, saveToSource, outputDir, isUploaded: false, ct);
    }

    public async Task<QueueSnapshotDto> AddUploadedFilesAsync(
        IEnumerable<PickedInputFile> files,
        ConversionProfile profile,
        bool saveToSource,
        string? outputDir,
        IProgress<double>? uploadProgress = null,
        CancellationToken ct = default)
    {
        string uploadRoot = GetServerUploadRoot();
        Directory.CreateDirectory(uploadRoot);

        var savedPaths = new List<string>();
        var fileList = files.ToList();
        int idx = 0;

        foreach (var f in fileList)
        {
            idx++;
            string safeName = Path.GetFileName(f.FileName);
            if (string.IsNullOrWhiteSpace(safeName)) safeName = $"upload_{Guid.NewGuid():N}.mp4";

            string destPath = Path.Combine(uploadRoot, $"{Guid.NewGuid():N}_{safeName}");
            if (!string.IsNullOrWhiteSpace(f.LocalPath) && File.Exists(f.LocalPath))
            {
                File.Copy(f.LocalPath, destPath, overwrite: true);
            }
            else if (f.OpenReadAsync != null)
            {
                await using var inStream = await f.OpenReadAsync(ct);
                await using var outStream = File.Create(destPath);
                await inStream.CopyToAsync(outStream, ct);
            }

            if (File.Exists(destPath))
            {
                savedPaths.Add(destPath);
            }
            uploadProgress?.Report(fileList.Count > 0 ? (double)idx / fileList.Count * 100.0 : 100.0);
        }

        return await AddPathsInternalAsync(savedPaths, profile, saveToSource: true, outputDir: null, isUploaded: true, ct);
    }

    private static string GetServerUploadRoot()
    {
        string? envUpload = Environment.GetEnvironmentVariable("VIDEOCONVERTER_UPLOAD_DIR");
        if (!string.IsNullOrWhiteSpace(envUpload)) return envUpload;
        return Path.Combine(Path.GetTempPath(), "VideoConverterUploads");
    }

    private async Task<QueueSnapshotDto> AddPathsInternalAsync(
        IEnumerable<string> paths,
        ConversionProfile profile,
        bool saveToSource,
        string? outputDir,
        bool isUploaded,
        CancellationToken ct)
    {
        var inputList = paths.ToList();
        HashSet<string> existingPaths;
        lock (_tasksLock)
        {
            existingPaths = new HashSet<string>(_tasks.Select(t => t.SourcePath), StringComparer.OrdinalIgnoreCase);
        }

        _isImporting = true;
        _importProgress = 0;
        _importStatusText = "正在扫描文件夹中的视频文件...";
        QueueSnapshotReceived?.Invoke(BuildSnapshot());

        bool addedAny = false;
        bool cancelled = false;
        bool probeCacheUpdated = false;
        int skippedBySuffix = 0;
        int skippedByBitrate = 0;
        var mergeInfos = new List<VideoFileInfo>();
        using var linkedCts = CreateImportCts(ct);
        var importCt = linkedCts.Token;

        try
        {
            var filesToAdd = await Task.Run(() =>
            {
                var collected = new List<string>();
                foreach (var p in inputList)
                {
                    importCt.ThrowIfCancellationRequested();
                    var found = _fileDiscoveryService.FindVideoFiles(p, recursive: true);
                    foreach (var f in found)
                    {
                        importCt.ThrowIfCancellationRequested();
                        if (!profile.MergeVideos && FileDiscoveryService.HasOutputSuffix(f, profile.OutputSuffix))
                        {
                            skippedBySuffix++;
                            continue;
                        }
                        if (!existingPaths.Contains(f))
                        {
                            existingPaths.Add(f);
                            collected.Add(f);
                        }
                    }
                }
                return collected;
            }, importCt);

            string ext = profile.Container == ContainerFormat.MP4 ? "mp4" : "mkv";
            string? targetDir = saveToSource || string.IsNullOrWhiteSpace(outputDir) ? null : outputDir;

            int total = filesToAdd.Count;
            if (total > 0)
            {
                var sw = Stopwatch.StartNew();

                for (int i = 0; i < total; i++)
                {
                    importCt.ThrowIfCancellationRequested();
                    string filePath = filesToAdd[i];
                    _importProgress = (i * 100.0) / total;
                    _importStatusText = $"正在读取视频信息 ({i + 1}/{total}): {Path.GetFileName(filePath)}";
                    if (i == 0 || sw.ElapsedMilliseconds >= 120)
                    {
                        QueueSnapshotReceived?.Invoke(BuildSnapshot());
                        sw.Restart();
                    }

                    var (probeInfo, fromCache) = await ProbeWithCacheAsync(filePath, importCt);
                    if (!fromCache)
                    {
                        probeCacheUpdated = true;
                    }

                    importCt.ThrowIfCancellationRequested();
                    if (profile.MergeVideos)
                    {
                        mergeInfos.Add(probeInfo);
                        _importProgress = ((i + 1) * 100.0) / total;
                        continue;
                    }

                    if (ShouldSkipByBitrate(profile, probeInfo, out int srcKbps, out int tgtKbps))
                    {
                        skippedByBitrate++;
                        WriteLog("INFO", "Import", $"跳过加载 [{Path.GetFileName(filePath)}] | 原始码率 {srcKbps} kbps 小于目标码率 {tgtKbps} kbps");
                        continue;
                    }

                    string targetPath = _fileDiscoveryService.GenerateOutputPath(filePath, ext, targetDir, profile.OutputSuffix);

                    var dto = new TranscodeTaskDto
                    {
                        Id = Guid.NewGuid().ToString("N"),
                        SourcePath = filePath,
                        OutputPath = targetPath,
                        FileName = Path.GetFileName(filePath),
                        FileInfo = probeInfo,
                        Status = ConversionTaskStatus.Ready,
                        TargetResolution = FormatResolutionDescription(profile.Resolution, profile.CustomLongEdge, probeInfo),
                        CodecSummary = $"{profile.Codec} / {profile.Container}",
                        EngineBadge = profile.Acceleration == HardwareVendor.CPU ? "CPU软编" : "硬件加速",
                        EngineColorHex = profile.Acceleration == HardwareVendor.CPU ? "#64748B" : "#10B981",
                        IsUploadedSource = isUploaded
                    };

                    lock (_tasksLock)
                    {
                        _tasks.Add(dto);
                    }
                    addedAny = true;
                    SignalWorkerDispatcher();

                    _importProgress = ((i + 1) * 100.0) / total;
                    if (sw.ElapsedMilliseconds >= 120 || i == total - 1)
                    {
                        UpdateSummaryText();
                        QueueSnapshotReceived?.Invoke(BuildSnapshot());
                        sw.Restart();
                    }
                }

                if (profile.MergeVideos && mergeInfos.Count > 0)
                {
                    string mergedOutput = _fileDiscoveryService.GenerateOutputPath(filesToAdd[0], ext, targetDir, profile.OutputSuffix + "_merged");
                    var mergeTask = new TranscodeTaskDto
                    {
                        Id = Guid.NewGuid().ToString("N"),
                        Kind = TaskKind.Merge,
                        MergeSourcePaths = filesToAdd.ToList(),
                        SourcePath = filesToAdd[0],
                        OutputPath = mergedOutput,
                        FileName = Path.GetFileName(mergedOutput),
                        FileInfo = BuildMergeFileInfo(mergeInfos),
                        Status = ConversionTaskStatus.Ready,
                        TargetResolution = "合并最低分辨率",
                        CodecSummary = $"{profile.Codec} / {profile.Container} / 合并",
                        EngineBadge = profile.Acceleration == HardwareVendor.CPU ? "CPU软编" : "硬件加速",
                        EngineColorHex = profile.Acceleration == HardwareVendor.CPU ? "#64748B" : "#10B981",
                        IsUploadedSource = isUploaded
                    };

                    lock (_tasksLock)
                    {
                        _tasks.Add(mergeTask);
                    }
                    addedAny = true;
                    SignalWorkerDispatcher();
                    WriteLog("INFO", "Import", $"已创建合并任务 | {mergeInfos.Count} 个视频 -> {Path.GetFileName(mergedOutput)}");
                }
            }
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
        }
        finally
        {
            if (probeCacheUpdated)
            {
                SaveProbeCache();
            }
            ReleaseImportCts(linkedCts);
            _isImporting = false;
            _importProgress = 0;
            _importStatusText = string.Empty;
        }

        if (addedAny)
        {
            UpdateSummaryText();
            WriteLog("INFO", "Import", $"导入完成 | {_statusSummary}");
        }
        if (skippedBySuffix > 0 || skippedByBitrate > 0)
        {
            string skipSummary = FormatImportSkipSummary(skippedBySuffix, skippedByBitrate);
            _statusSummary = string.IsNullOrWhiteSpace(_statusSummary) || !addedAny
                ? skipSummary
                : $"{_statusSummary} | {skipSummary}";
            WriteLog("INFO", "Import", skipSummary);
        }
        if (cancelled)
        {
            _statusSummary = addedAny ? $"{_statusSummary} (已取消剩余导入)" : "已取消文件导入";
            WriteLog("WARN", "Import", _statusSummary);
        }

        var snapshot = BuildSnapshot();
        QueueSnapshotReceived?.Invoke(snapshot);
        return snapshot;
    }

    public Task<ServerDirectoryListing> BrowseServerDirectoryAsync(string? path, bool forceRefresh = false, CancellationToken ct = default)
    {
        var existingRoots = _allowedMediaRoots.Where(Directory.Exists).ToList();
        if (existingRoots.Count == 0)
        {
            existingRoots.Add(AppContext.BaseDirectory);
        }

        string currentPath = string.IsNullOrWhiteSpace(path)
            ? existingRoots[0]
            : Path.GetFullPath(path);

        if (!IsPathWithinAllowedRoots(currentPath) || !Directory.Exists(currentPath))
        {
            currentPath = existingRoots[0];
        }

        if (!forceRefresh && _serverBrowseCache.TryGetValue(currentPath, out var cachedListing))
        {
            return Task.FromResult(cachedListing);
        }

        string? parentPath = Directory.GetParent(currentPath)?.FullName;
        if (parentPath != null && !IsPathWithinAllowedRoots(parentPath))
        {
            parentPath = null;
        }

        var entries = new List<ServerDirectoryEntry>();
        try
        {
            foreach (var dir in Directory.EnumerateDirectories(currentPath).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            {
                entries.Add(new ServerDirectoryEntry
                {
                    Name = Path.GetFileName(dir),
                    FullPath = dir,
                    IsDirectory = true
                });
            }

            foreach (var file in Directory.EnumerateFiles(currentPath).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            {
                if (_fileDiscoveryService.IsSupportedVideoFile(file))
                {
                    long len = 0;
                    try { len = new FileInfo(file).Length; } catch { }
                    entries.Add(new ServerDirectoryEntry
                    {
                        Name = Path.GetFileName(file),
                        FullPath = file,
                        IsDirectory = false,
                        IsVideo = true,
                        SizeBytes = len
                    });
                }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"BrowseServerDirectoryAsync error: {ex.Message}");
        }

        var listing = new ServerDirectoryListing
        {
            CurrentPath = currentPath,
            ParentPath = parentPath,
            RootPaths = existingRoots,
            Entries = entries
        };
        _serverBrowseCache[currentPath] = listing;
        return Task.FromResult(listing);
    }

    public bool IsPathWithinAllowedRoots(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        try
        {
            string full = Path.GetFullPath(path);
            foreach (var root in _allowedMediaRoots)
            {
                string normRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (string.Equals(full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), normRoot, StringComparison.OrdinalIgnoreCase))
                    return true;
                if (full.StartsWith(normRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }
        catch { }
        return false;
    }

    // ================= MULTI-SERVER SAMBA / SMB2+3 =================
    public Task<IReadOnlyList<SambaServerConfig>> GetSambaServersAsync(CancellationToken ct = default)
    {
        var settings = _settingsService.LoadSettings();
        return Task.FromResult<IReadOnlyList<SambaServerConfig>>(settings.SambaServers ?? new List<SambaServerConfig>());
    }

    public Task<SambaServerConfig> SaveSambaServerAsync(SambaServerConfig server, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(server.Id))
        {
            server.Id = Guid.NewGuid().ToString("N");
        }
        if (string.IsNullOrWhiteSpace(server.Name))
        {
            server.Name = server.Host;
        }

        var settings = _settingsService.LoadSettings();
        settings.SambaServers ??= new List<SambaServerConfig>();
        int idx = settings.SambaServers.FindIndex(s => s.Id == server.Id);
        if (idx >= 0)
        {
            settings.SambaServers[idx] = server;
        }
        else
        {
            settings.SambaServers.Add(server);
        }
        _settingsService.SaveSettings(settings);
        InvalidateSambaCache(server.Id);
        return Task.FromResult(server);
    }

    public Task DeleteSambaServerAsync(string serverId, CancellationToken ct = default)
    {
        var settings = _settingsService.LoadSettings();
        settings.SambaServers?.RemoveAll(s => s.Id == serverId);
        _settingsService.SaveSettings(settings);
        InvalidateSambaCache(serverId);
        return Task.CompletedTask;
    }

    public Task<SambaConnectionTestResult> TestSambaConnectionAsync(SambaServerConfig server, CancellationToken ct = default)
        => _sambaService.TestConnectionAsync(server, ct);

    public async Task<SambaDirectoryListing> BrowseSambaDirectoryAsync(
        string serverId,
        string? shareName,
        string? relativePath,
        bool forceRefresh = false,
        CancellationToken ct = default)
    {
        var server = FindSambaServer(serverId)
            ?? throw new KeyNotFoundException($"未找到 ID 为 {serverId} 的 Samba 服务器配置。");

        string cacheKey = $"{serverId}|{shareName ?? string.Empty}|{relativePath ?? string.Empty}";
        if (!forceRefresh && _sambaBrowseCache.TryGetValue(cacheKey, out var cachedListing))
        {
            return cachedListing;
        }

        var listing = await _sambaService.BrowseDirectoryAsync(server, shareName, relativePath, ct);
        _sambaBrowseCache[cacheKey] = listing;
        return listing;
    }

    public async Task<QueueSnapshotDto> AddSambaPathsAsync(AddSambaPathsRequest request, CancellationToken ct = default)
    {
        var server = FindSambaServer(request.ServerId)
            ?? throw new KeyNotFoundException($"未找到 ID 为 {request.ServerId} 的 Samba 服务器配置。");

        _isImporting = true;
        _importProgress = 0;
        _importStatusText = "正在扫描 Samba 共享目录中的视频文件...";
        QueueSnapshotReceived?.Invoke(BuildSnapshot());

        bool addedAny = false;
        bool cancelled = false;
        using var linkedCts = CreateImportCts(ct);
        var importCt = linkedCts.Token;

        try
        {
            string shareName = string.IsNullOrWhiteSpace(request.ShareName) ? server.ShareName : request.ShareName;
            var discovered = await _sambaService.FindVideoFilesAsync(server, shareName, request.Paths, recursive: true, importCt);

            HashSet<string> existingPaths;
            lock (_tasksLock)
            {
                existingPaths = new HashSet<string>(_tasks.Select(t => t.SourcePath), StringComparer.OrdinalIgnoreCase);
            }

            int skippedBySuffix = 0;
            var entriesToAdd = new List<SambaDirectoryEntry>();
            foreach (var entry in discovered)
            {
                if (!request.Profile.MergeVideos && FileDiscoveryService.HasOutputSuffix(entry.Name, request.Profile.OutputSuffix))
                {
                    skippedBySuffix++;
                    continue;
                }
                if (existingPaths.Add(entry.FullSambaUri))
                {
                    entriesToAdd.Add(entry);
                }
            }

            string ext = request.Profile.Container == ContainerFormat.MP4 ? "mp4" : "mkv";
            string? targetDir = request.SaveToSourceDirectory || string.IsNullOrWhiteSpace(request.OutputDirectory)
                ? null
                : request.OutputDirectory;

            int total = entriesToAdd.Count;
            var sw = Stopwatch.StartNew();

            if (request.Profile.MergeVideos && total > 0)
            {
                string mergedOutput = GenerateTaskOutputPath(entriesToAdd[0].FullSambaUri, ext, targetDir, request.Profile.OutputSuffix + "_merged");
                var mergeInfos = entriesToAdd.Select(e => new VideoFileInfo
                {
                    FilePath = e.FullSambaUri,
                    FileName = e.Name,
                    FileSizeBytes = e.SizeBytes
                }).ToList();

                var mergeTask = new TranscodeTaskDto
                {
                    Id = Guid.NewGuid().ToString("N"),
                    Kind = TaskKind.Merge,
                    MergeSourcePaths = entriesToAdd.Select(e => e.FullSambaUri).ToList(),
                    SourcePath = entriesToAdd[0].FullSambaUri,
                    OutputPath = mergedOutput,
                    FileName = Path.GetFileName(mergedOutput),
                    FileInfo = BuildMergeFileInfo(mergeInfos),
                    Status = ConversionTaskStatus.Ready,
                    TargetResolution = "合并最低分辨率",
                    CodecSummary = $"{request.Profile.Codec} / {request.Profile.Container} / 合并",
                    EngineBadge = request.Profile.Acceleration == HardwareVendor.CPU ? "SMB · CPU软编" : "SMB · 硬件加速",
                    EngineColorHex = request.Profile.Acceleration == HardwareVendor.CPU ? "#64748B" : "#10B981"
                };

                lock (_tasksLock)
                {
                    _tasks.Add(mergeTask);
                }
                addedAny = true;
                WriteLog("INFO", "Import", $"已创建 Samba 合并任务 | {total} 个视频 -> {Path.GetFileName(mergedOutput)}");
            }
            else
            {
                for (int i = 0; i < total; i++)
                {
                    importCt.ThrowIfCancellationRequested();
                    var entry = entriesToAdd[i];

                    string outputPath = GenerateTaskOutputPath(entry.FullSambaUri, ext, targetDir, request.Profile.OutputSuffix);
                    var dto = new TranscodeTaskDto
                    {
                        Id = Guid.NewGuid().ToString("N"),
                        SourcePath = entry.FullSambaUri,
                        OutputPath = outputPath,
                        FileName = entry.Name,
                        FileInfo = new VideoFileInfo
                        {
                            FilePath = entry.FullSambaUri,
                            FileName = entry.Name,
                            FileSizeBytes = entry.SizeBytes
                        },
                        Status = ConversionTaskStatus.Ready,
                        TargetResolution = FormatResolutionDescription(request.Profile.Resolution, request.Profile.CustomLongEdge),
                        CodecSummary = $"{request.Profile.Codec} / {request.Profile.Container}",
                        EngineBadge = request.Profile.Acceleration == HardwareVendor.CPU ? "SMB · CPU软编" : "SMB · 硬件加速",
                        EngineColorHex = request.Profile.Acceleration == HardwareVendor.CPU ? "#64748B" : "#10B981"
                    };

                    lock (_tasksLock)
                    {
                        _tasks.Add(dto);
                    }
                    addedAny = true;

                    _importProgress = ((i + 1) * 100.0) / total;
                    _importStatusText = $"正在添加 Samba 视频 ({i + 1}/{total}): {entry.Name}";
                    if (sw.ElapsedMilliseconds >= 120 || i == total - 1)
                    {
                        UpdateSummaryText();
                        QueueSnapshotReceived?.Invoke(BuildSnapshot());
                        sw.Restart();
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
        }
        finally
        {
            ReleaseImportCts(linkedCts);
            _isImporting = false;
            _importProgress = 0;
            _importStatusText = string.Empty;
        }

        if (addedAny)
        {
            UpdateSummaryText();
        }
        if (cancelled)
        {
            _statusSummary = addedAny ? $"{_statusSummary} (已取消剩余导入)" : "已取消 Samba 文件导入";
        }
        var snapshot = BuildSnapshot();
        QueueSnapshotReceived?.Invoke(snapshot);
        return snapshot;
    }

    private SambaServerConfig? FindSambaServer(string serverId)
    {
        var settings = _settingsService.LoadSettings();
        return settings.SambaServers?.FirstOrDefault(s => s.Id == serverId);
    }

    private string GenerateTaskOutputPath(string sourcePath, string ext, string? targetDir, string? outputSuffix = "_converted")
    {
        string suffix = ConversionProfile.NormalizeOutputSuffix(outputSuffix);
        if (SambaService.TryParseSambaUri(sourcePath, out var serverId, out var shareName, out var relPath))
        {
            string baseName = Path.GetFileNameWithoutExtension(relPath);
            if (string.IsNullOrWhiteSpace(targetDir))
            {
                string normRel = relPath.Replace('\\', '/');
                int lastSlash = normRel.LastIndexOf('/');
                string dirPart = lastSlash > 0 ? normRel.Substring(0, lastSlash) : string.Empty;
                string outRel = string.IsNullOrEmpty(dirPart)
                    ? $"{baseName}{suffix}.{ext}"
                    : $"{dirPart}/{baseName}{suffix}.{ext}";
                return SambaService.BuildSambaUri(serverId, shareName, outRel);
            }

            return _fileDiscoveryService.GenerateOutputPath(Path.GetFileName(relPath), ext, targetDir, suffix);
        }

        return _fileDiscoveryService.GenerateOutputPath(sourcePath, ext, targetDir, suffix);
    }

    private static bool ShouldSkipByBitrate(
        ConversionProfile profile,
        VideoFileInfo fileInfo,
        out int sourceBitrateKbps,
        out int targetBitrateKbps)
    {
        sourceBitrateKbps = fileInfo.EffectiveBitrateKbps;
        targetBitrateKbps = BitrateEstimator.EstimateTargetBitrateKbps(profile, fileInfo);
        return profile.SkipIfSourceBitrateLower &&
               sourceBitrateKbps > 0 &&
               targetBitrateKbps > 0 &&
               sourceBitrateKbps < targetBitrateKbps;
    }

    private static VideoFileInfo BuildMergeFileInfo(IReadOnlyList<VideoFileInfo> sources)
    {
        long totalBytes = 0;
        double totalSeconds = 0;
        int minWidth = 0;
        int minHeight = 0;

        foreach (var source in sources)
        {
            totalBytes += source.FileSizeBytes;
            totalSeconds += source.Duration.TotalSeconds;
            if (source.Width > 0 && source.Height > 0)
            {
                if (minWidth == 0 || (long)source.Width * source.Height < (long)minWidth * minHeight)
                {
                    minWidth = source.Width;
                    minHeight = source.Height;
                }
            }
        }

        return new VideoFileInfo
        {
            FilePath = sources[0].FilePath,
            FileName = $"{sources.Count} 个视频合并",
            FileSizeBytes = totalBytes,
            Duration = TimeSpan.FromSeconds(totalSeconds),
            Width = minWidth,
            Height = minHeight,
            BitrateKbps = totalSeconds > 0 ? (int)(totalBytes * 8.0 / totalSeconds / 1000.0) : 0,
            VideoCodec = sources[0].VideoCodec,
            AudioCodec = sources[0].AudioCodec
        };
    }

    private static string FormatImportSkipSummary(int skippedBySuffix, int skippedByBitrate)
    {
        var parts = new List<string>();
        if (skippedBySuffix > 0) parts.Add($"已含后缀 {skippedBySuffix} 个");
        if (skippedByBitrate > 0) parts.Add($"码率已达标 {skippedByBitrate} 个");
        return $"已跳过加载: {string.Join("、", parts)}";
    }

    public async Task StartAllAsync(StartQueueRequest request, CancellationToken ct = default)
    {
        if (_isRunning) return;

        if (!_ffmpegService.IsFFmpegAvailable())
        {
            await AutoDetectFFmpegAsync(ct);
            if (!_ffmpegService.IsFFmpegAvailable())
            {
                _statusSummary = "警告：请先等待 FFmpeg 自动下载完成或手动指定路径！";
                QueueSnapshotReceived?.Invoke(BuildSnapshot());
                return;
            }
        }

        if (request.MaxConcurrentTasks.HasValue)
        {
            int clamped = Math.Clamp(request.MaxConcurrentTasks.Value, 1, 8);
            Volatile.Write(ref _maxConcurrentTasks, clamped);
        }

        int eligibleCount = 0;
        lock (_tasksLock)
        {
            if (request.TaskOrderIds is { Count: > 0 })
            {
                ApplyTaskOrderLocked(request.TaskOrderIds);
            }

            foreach (var t in _tasks)
            {
                if (t.Status == ConversionTaskStatus.Failed || t.Status == ConversionTaskStatus.Cancelled)
                {
                    t.Status = ConversionTaskStatus.Ready;
                    t.Progress = 0;
                    t.Speed = "0.0x";
                    t.Fps = 0;
                    t.Eta = "--:--";
                    t.ErrorMessage = string.Empty;
                }
                if (t.Status == ConversionTaskStatus.Ready)
                {
                    eligibleCount++;
                }
            }
        }

        if (eligibleCount == 0) return;

        while (_workerSignal.CurrentCount > 0)
        {
            _workerSignal.Wait(0);
        }

        _isRunning = true;
        _isAllPaused = false;
        _lastStartRequest = request;
        if (_priorBatchElapsedSeconds <= 0)
        {
            _batchStartedAt = DateTimeOffset.Now;
            _batchElapsedSeconds = 0;
        }
        _batchCompletedAt = null;
        _batchSw = Stopwatch.StartNew();
        _queueCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        WriteLog("INFO", "Queue", $"开始批量转码: 共 {eligibleCount} 个待处理任务 | 同时处理数: {Volatile.Read(ref _maxConcurrentTasks)}");
        QueueSnapshotReceived?.Invoke(BuildSnapshot());
        PersistQueueStateSync(wasRunningOverride: true);

        var activeWorkers = new List<Task>();
        try
        {
            while (!_queueCts.IsCancellationRequested)
            {
                activeWorkers.RemoveAll(t => t.IsCompleted);

                int limit = Volatile.Read(ref _maxConcurrentTasks);
                while (activeWorkers.Count < limit && !_queueCts.IsCancellationRequested)
                {
                    var nextTask = TryClaimNextReadyTask();
                    if (nextTask == null) break;
                    activeWorkers.Add(ProcessSingleTaskAsync(nextTask, request, _queueCts.Token));
                }

                if (activeWorkers.Count == 0)
                {
                    break;
                }

                using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(_queueCts.Token);
                var signalWait = _workerSignal.WaitAsync(waitCts.Token);
                var anyWorker = Task.WhenAny(activeWorkers);
                await Task.WhenAny(anyWorker, signalWait).ConfigureAwait(false);
                waitCts.Cancel();
                _ = signalWait.ContinueWith(static _ => { }, TaskContinuationOptions.ExecuteSynchronously);
            }

            if (activeWorkers.Count > 0)
            {
                try
                {
                    await Task.WhenAll(activeWorkers).ConfigureAwait(false);
                }
                catch { }
            }
        }
        finally
        {
            if (!_isShuttingDown)
            {
                _isRunning = false;
                if (_batchStartedAt != null)
                {
                    _batchCompletedAt = DateTimeOffset.Now;
                }
                if (_batchSw != null)
                {
                    _batchElapsedSeconds = _priorBatchElapsedSeconds + _batchSw.Elapsed.TotalSeconds;
                    _batchSw = null;
                }
                _priorBatchElapsedSeconds = 0;
                WriteLog("INFO", "Queue", $"批量队列结束 | {_statusSummary} | 总耗时: {TimeSpan.FromSeconds(_batchElapsedSeconds):hh\\:mm\\:ss}");
                UpdateSummaryText();
                QueueSnapshotReceived?.Invoke(BuildSnapshot());
                PersistQueueStateSync(wasRunningOverride: false);
            }
        }
    }

    private void SignalWorkerDispatcher()
    {
        if (_isRunning)
        {
            _workerSignal.Release();
        }
    }

    private TranscodeTaskDto? TryClaimNextReadyTask()
    {
        lock (_tasksLock)
        {
            var next = _tasks.FirstOrDefault(t => t.Status == ConversionTaskStatus.Ready);
            if (next == null) return null;
            next.Status = ConversionTaskStatus.Processing;
            next.Progress = 0;
            next.StartedAt = DateTimeOffset.Now;
            next.CompletedAt = null;
            next.ElapsedSeconds = 0;
            next.ErrorMessage = string.Empty;
            return next;
        }
    }

    private async Task ProcessSingleTaskAsync(TranscodeTaskDto task, StartQueueRequest request, CancellationToken batchToken)
    {
        if (task.Kind == TaskKind.Merge)
        {
            await ProcessMergeTaskAsync(task, request, batchToken);
            return;
        }

        var profile = request.Profile;
        string ext = profile.Container == ContainerFormat.MP4 ? "mp4" : "mkv";
        string? targetDir = request.SaveToSourceDirectory || string.IsNullOrWhiteSpace(request.OutputDirectory)
            ? null
            : request.OutputDirectory;

        task.OutputPath = GenerateTaskOutputPath(task.SourcePath, ext, targetDir);
        task.TargetResolution = FormatResolutionDescription(profile.Resolution, profile.CustomLongEdge, task.FileInfo);
        task.CodecSummary = $"{profile.Codec} / {profile.Container}";

        var hwSnapshot = DetectHardwareWithCurrentFFmpeg();
        HardwareVendor activeVendor = profile.Acceleration;
        string? activeDeviceId = profile.HardwareDeviceId;
        if (activeVendor == HardwareVendor.Auto)
        {
            activeVendor = hwSnapshot.RecommendedVendor;
            activeDeviceId = hwSnapshot.RecommendedDeviceId;
        }

        var effectiveProfile = new ConversionProfile
        {
            Codec = profile.Codec,
            Container = profile.Container,
            Resolution = profile.Resolution,
            CustomLongEdge = profile.CustomLongEdge,
            Acceleration = activeVendor,
            HardwareDeviceId = activeDeviceId,
            Quality = profile.Quality,
            Preset = profile.Preset,
            CopyAudio = profile.CopyAudio,
            OutputDirectory = profile.OutputDirectory,
            OutputSuffix = profile.OutputSuffix,
            OverwriteExisting = profile.OverwriteExisting,
            SkipIfSourceBitrateLower = profile.SkipIfSourceBitrateLower,
            MergeVideos = profile.MergeVideos,
            ForcedWidth = profile.ForcedWidth,
            ForcedHeight = profile.ForcedHeight
        };

        if (activeVendor != HardwareVendor.CPU)
        {
            string devBadge = string.IsNullOrWhiteSpace(activeDeviceId)
                ? activeVendor.ToString()
                : $"{activeVendor} ({Path.GetFileName(activeDeviceId)})";
            task.EngineBadge = $"{devBadge} 硬解+硬编";
            task.EngineColorHex = "#10B981";
        }
        else
        {
            task.EngineBadge = "CPU多核软编";
            task.EngineColorHex = "#64748B";
        }

        var taskSw = Stopwatch.StartNew();
        using var taskCts = CancellationTokenSource.CreateLinkedTokenSource(batchToken);
        _taskCtsMap[task.Id] = taskCts;
        WriteLog("INFO", "Transcode", $"开始转码 [{task.FileName}] | 引擎: {task.EngineBadge} | 规格: {task.CodecSummary} / {task.TargetResolution}");
        UpdateSummaryText();
        NotifyTaskUpdated(task);
        QueueSnapshotReceived?.Invoke(BuildSnapshot());

        string? stagingDir = null;
        string effectiveInput = task.SourcePath;
        string effectiveOutput = task.OutputPath;
        bool isSambaSource = SambaService.TryParseSambaUri(task.SourcePath, out var srcServerId, out var srcShare, out var srcRel);
        bool isSambaOutput = SambaService.TryParseSambaUri(task.OutputPath, out var outServerId, out var outShare, out var outRel);

        try
        {
            if (isSambaSource)
            {
                var srcServer = FindSambaServer(srcServerId)
                    ?? throw new InvalidOperationException($"找不到源 Samba 服务器配置 ({srcServerId})");

                stagingDir = Path.Combine(Path.GetTempPath(), "VideoConverterSamba", task.Id);
                Directory.CreateDirectory(stagingDir);

                effectiveInput = Path.Combine(stagingDir, Path.GetFileName(srcRel));
                task.EngineBadge = "SMB 拉取源视频...";
                NotifyTaskUpdated(task);

                await _sambaService.DownloadFileAsync(
                    srcServer,
                    srcShare,
                    srcRel,
                    effectiveInput,
                    new Progress<double>(pct =>
                    {
                        task.Progress = Math.Clamp(pct * 0.05, 0, 5.0);
                        NotifyTaskUpdated(task);
                    }),
                    taskCts.Token);

                task.FileInfo = await _ffmpegService.ProbeVideoAsync(effectiveInput, taskCts.Token);

                if (isSambaOutput)
                {
                    effectiveOutput = Path.Combine(stagingDir, Path.GetFileName(outRel));
                }

                task.EngineBadge = activeVendor != HardwareVendor.CPU
                    ? $"{activeVendor} 硬解+硬编"
                    : "CPU多核软编";
                task.TargetResolution = FormatResolutionDescription(profile.Resolution, profile.CustomLongEdge, task.FileInfo);
                NotifyTaskUpdated(task);
            }

            if (ShouldSkipByBitrate(effectiveProfile, task.FileInfo, out int sourceBitrateKbps, out int targetBitrateKbps))
            {
                task.Status = ConversionTaskStatus.Skipped;
                task.Progress = 100.0;
                task.Fps = 0;
                task.Speed = "--";
                task.Eta = "--";
                task.OutputPath = string.Empty;
                task.OutputSizeBytes = 0;
                task.CanDownload = false;
                task.SourceDeleted = false;
                task.ErrorMessage = string.Empty;
                task.EngineBadge = $"码率已达标 ({sourceBitrateKbps} < {targetBitrateKbps}k)";
                task.EngineColorHex = "#8B5CF6";
                task.CompletedAt = DateTimeOffset.Now;
                task.ElapsedSeconds = taskSw.Elapsed.TotalSeconds;
                WriteLog("INFO", "Transcode", $"跳过转码 [{task.FileName}] | 原始码率 {sourceBitrateKbps} kbps 小于目标码率 {targetBitrateKbps} kbps");
                return;
            }

            if (!isSambaOutput)
            {
                string? outDir = Path.GetDirectoryName(effectiveOutput);
                if (!string.IsNullOrWhiteSpace(outDir))
                {
                    Directory.CreateDirectory(outDir);
                }
            }

            var progressNotifySw = Stopwatch.StartNew();
            var progress = new Progress<TranscodeProgress>(p =>
            {
                ApplyProgressToDto(task, p);
                task.ElapsedSeconds = taskSw.Elapsed.TotalSeconds;
                RecalculateGlobalProgress(task.Speed);
                if (progressNotifySw.ElapsedMilliseconds >= 500 || p.Percentage >= 100.0)
                {
                    progressNotifySw.Restart();
                    NotifyTaskUpdated(task);
                }
            });

            bool hardwareFailed = false;

            try
            {
                await _ffmpegService.TranscodeAsync(
                    effectiveInput,
                    effectiveOutput,
                    effectiveProfile,
                    task.FileInfo,
                    activeVendor,
                    progress,
                    proc => _activeProcesses[task.Id] = proc,
                    taskCts.Token);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                if (activeVendor != HardwareVendor.CPU && !batchToken.IsCancellationRequested)
                {
                    hardwareFailed = true;
                }
                else
                {
                    throw new InvalidOperationException(ex.Message, ex);
                }
            }

            if (hardwareFailed && !batchToken.IsCancellationRequested)
            {
                _statusSummary = $"硬件加速 ({activeVendor}) 不可用，已自动回退到 CPU 软编重试...";
                WriteLog("WARN", "Transcode", $"[{task.FileName}] {activeVendor} 硬件加速失败，已回退 CPU 软编重试");
                task.Status = ConversionTaskStatus.Processing;
                task.Progress = 0;
                task.EngineBadge = "显卡不兼容已切CPU软编";
                task.EngineColorHex = "#D97706";
                task.ErrorMessage = string.Empty;
                NotifyTaskUpdated(task);

                using var fallbackCts = CancellationTokenSource.CreateLinkedTokenSource(batchToken);
                _taskCtsMap[task.Id] = fallbackCts;

                await _ffmpegService.TranscodeAsync(
                    effectiveInput,
                    effectiveOutput,
                    effectiveProfile,
                    task.FileInfo,
                    HardwareVendor.CPU,
                    progress,
                    proc => _activeProcesses[task.Id] = proc,
                    fallbackCts.Token);
            }

            long outputBytes = 0;
            try
            {
                if (File.Exists(effectiveOutput))
                {
                    outputBytes = new FileInfo(effectiveOutput).Length;
                }
            }
            catch { }
            task.OutputSizeBytes = outputBytes;

            if (isSambaOutput)
            {
                var outServer = FindSambaServer(outServerId)
                    ?? throw new InvalidOperationException($"找不到目标 Samba 服务器配置 ({outServerId})");

                task.EngineBadge = "SMB 回传结果...";
                NotifyTaskUpdated(task);

                string finalRemoteRel = await ResolveUniqueRemoteSambaOutputAsync(outServer, outShare, outRel, taskCts.Token);
                task.OutputPath = SambaService.BuildSambaUri(outServerId, outShare, finalRemoteRel);

                await _sambaService.UploadFileAsync(outServer, outShare, finalRemoteRel, effectiveOutput, null, taskCts.Token);
            }

            task.Status = ConversionTaskStatus.Completed;
            task.Progress = 100.0;
            task.CompletedAt = DateTimeOffset.Now;
            task.ElapsedSeconds = taskSw.Elapsed.TotalSeconds;
            task.CanDownload = isSambaOutput || File.Exists(task.OutputPath);
            task.ErrorMessage = string.Empty;
            WriteLog("INFO", "Transcode", $"完成转码 [{task.FileName}] | 输出: {VideoFileInfo.FormatByteSize(outputBytes)} | 耗时: {TimeSpan.FromSeconds(task.ElapsedSeconds):hh\\:mm\\:ss}");

            if (request.DeleteSourceAfterConversion && !task.IsUploadedSource)
            {
                if (isSambaSource)
                {
                    await TryDeleteSambaSourceAsync(task, srcServerId, srcShare, srcRel, taskCts.Token);
                }
                else
                {
                    TryDeleteSourceFile(task);
                }
            }
        }
        catch (OperationCanceledException)
        {
            task.Status = ConversionTaskStatus.Cancelled;
            task.CompletedAt = DateTimeOffset.Now;
            task.ElapsedSeconds = taskSw.Elapsed.TotalSeconds;
            WriteLog("WARN", "Transcode", $"已取消任务 [{task.FileName}] | 耗时: {TimeSpan.FromSeconds(task.ElapsedSeconds):hh\\:mm\\:ss}");
        }
        catch (Exception ex)
        {
            task.Status = ConversionTaskStatus.Failed;
            task.CompletedAt = DateTimeOffset.Now;
            task.ElapsedSeconds = taskSw.Elapsed.TotalSeconds;
            task.ErrorMessage = ex.Message;
            WriteLog("ERROR", "Transcode", $"转码失败 [{task.FileName}]: {ex.Message}");
        }
        finally
        {
            if (!string.IsNullOrEmpty(stagingDir) && Directory.Exists(stagingDir))
            {
                try { Directory.Delete(stagingDir, recursive: true); } catch { }
            }

            _activeProcesses.TryRemove(task.Id, out _);
            _taskCtsMap.TryRemove(task.Id, out _);
            UpdateSummaryText();
            NotifyTaskUpdated(task);
            QueueSnapshotReceived?.Invoke(BuildSnapshot());
        }
    }

    private async Task ProcessMergeTaskAsync(TranscodeTaskDto task, StartQueueRequest request, CancellationToken batchToken)
    {
        var profile = request.Profile;
        var taskSw = Stopwatch.StartNew();
        string? stagingDir = null;
        using var taskCts = CancellationTokenSource.CreateLinkedTokenSource(batchToken);
        _taskCtsMap[task.Id] = taskCts;

        try
        {
            var hwSnapshot = DetectHardwareWithCurrentFFmpeg();
            HardwareVendor activeVendor = profile.Acceleration;
            string? activeDeviceId = profile.HardwareDeviceId;
            if (activeVendor == HardwareVendor.Auto)
            {
                activeVendor = hwSnapshot.RecommendedVendor;
                activeDeviceId = hwSnapshot.RecommendedDeviceId;
            }

            var effectiveProfile = new ConversionProfile
            {
                Codec = profile.Codec,
                Container = profile.Container,
                Resolution = profile.Resolution,
                CustomLongEdge = profile.CustomLongEdge,
                Acceleration = activeVendor,
                HardwareDeviceId = activeDeviceId,
                Quality = profile.Quality,
                Preset = profile.Preset,
                CopyAudio = false,
                MergeVideos = true,
                OutputDirectory = profile.OutputDirectory,
                OutputSuffix = profile.OutputSuffix,
                OverwriteExisting = profile.OverwriteExisting,
                SkipIfSourceBitrateLower = false
            };

            string engineLabel = activeVendor == HardwareVendor.CPU ? "合并 · CPU软编" : $"合并 · {activeVendor}";
            task.EngineBadge = engineLabel;
            task.EngineColorHex = activeVendor == HardwareVendor.CPU ? "#64748B" : "#10B981";
            task.CodecSummary = $"{profile.Codec} / {profile.Container} / 合并";
            task.TargetResolution = "合并最低分辨率";
            NotifyTaskUpdated(task);

            var sources = task.MergeSourcePaths.Count > 0
                ? task.MergeSourcePaths.ToList()
                : new List<string> { task.SourcePath };
            var localSources = new List<string>();

            for (int i = 0; i < sources.Count; i++)
            {
                taskCts.Token.ThrowIfCancellationRequested();
                string source = sources[i];
                if (SambaService.TryParseSambaUri(source, out string srcServerId, out string srcShare, out string srcRel))
                {
                    var server = FindSambaServer(srcServerId)
                        ?? throw new InvalidOperationException($"找不到源 Samba 服务器配置 ({srcServerId})");

                    stagingDir ??= Path.Combine(Path.GetTempPath(), "VideoConverterMergeSmb", task.Id);
                    Directory.CreateDirectory(stagingDir);
                    string localSource = Path.Combine(stagingDir, $"source_{i:D4}_{Path.GetFileName(srcRel)}");
                    task.EngineBadge = "SMB 拉取源视频...";
                    NotifyTaskUpdated(task);

                    await _sambaService.DownloadFileAsync(server, srcShare, srcRel, localSource, null, taskCts.Token);
                    localSources.Add(localSource);
                }
                else
                {
                    localSources.Add(source);
                }
            }

            string ext = profile.Container == ContainerFormat.MP4 ? ".mp4" : ".mkv";
            string effectiveOutput = task.OutputPath;
            bool isSambaOutput = SambaService.TryParseSambaUri(task.OutputPath, out string outServerId, out string outShare, out string outRel);
            if (isSambaOutput)
            {
                stagingDir ??= Path.Combine(Path.GetTempPath(), "VideoConverterMergeSmb", task.Id);
                Directory.CreateDirectory(stagingDir);
                effectiveOutput = Path.Combine(stagingDir, $"merged_{task.Id}{ext}");
            }

            var progressNotifySw = Stopwatch.StartNew();
            var progress = new Progress<TranscodeProgress>(p =>
            {
                ApplyProgressToDto(task, p);
                RecalculateGlobalProgress(p.Speed);
                if (progressNotifySw.ElapsedMilliseconds >= 500 || p.Percentage >= 100.0)
                {
                    progressNotifySw.Restart();
                    NotifyTaskUpdated(task);
                }
            });

            WriteLog("INFO", "Transcode", $"开始合并 [{task.FileName}] | {localSources.Count} 个视频");
            await _ffmpegService.MergeVideosAsync(localSources, effectiveOutput, effectiveProfile, activeVendor, progress, proc => _activeProcesses[task.Id] = proc, taskCts.Token);

            long outputBytes = File.Exists(effectiveOutput) ? new FileInfo(effectiveOutput).Length : 0;
            task.OutputSizeBytes = outputBytes;

            if (isSambaOutput)
            {
                var outServer = FindSambaServer(outServerId)
                    ?? throw new InvalidOperationException($"找不到目标 Samba 服务器配置 ({outServerId})");

                task.EngineBadge = "SMB 回传合并结果...";
                NotifyTaskUpdated(task);

                string finalRemoteRel = await ResolveUniqueRemoteSambaOutputAsync(outServer, outShare, outRel, taskCts.Token);
                task.OutputPath = SambaService.BuildSambaUri(outServerId, outShare, finalRemoteRel);
                await _sambaService.UploadFileAsync(outServer, outShare, finalRemoteRel, effectiveOutput, null, taskCts.Token);
            }

            task.Status = ConversionTaskStatus.Completed;
            task.Progress = 100.0;
            task.CompletedAt = DateTimeOffset.Now;
            task.ElapsedSeconds = taskSw.Elapsed.TotalSeconds;
            task.CanDownload = isSambaOutput || File.Exists(task.OutputPath);
            task.ErrorMessage = string.Empty;
            WriteLog("INFO", "Transcode", $"完成合并 [{task.FileName}] | 输出: {VideoFileInfo.FormatByteSize(outputBytes)} | 耗时: {TimeSpan.FromSeconds(task.ElapsedSeconds):hh\\:mm\\:ss}");

            if (request.DeleteSourceAfterConversion && !task.IsUploadedSource)
            {
                foreach (string source in sources)
                {
                    if (SambaService.TryParseSambaUri(source, out _, out _, out _))
                    {
                        continue;
                    }

                    try
                    {
                        if (File.Exists(source)) File.Delete(source);
                    }
                    catch (Exception ex)
                    {
                        WriteLog("WARN", "Transcode", $"删除合并源文件失败 [{Path.GetFileName(source)}]: {ex.Message}");
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            task.Status = ConversionTaskStatus.Cancelled;
            task.CompletedAt = DateTimeOffset.Now;
            task.ElapsedSeconds = taskSw.Elapsed.TotalSeconds;
            WriteLog("WARN", "Transcode", $"已取消合并 [{task.FileName}] | 耗时: {TimeSpan.FromSeconds(task.ElapsedSeconds):hh\\:mm\\:ss}");
        }
        catch (Exception ex)
        {
            task.Status = ConversionTaskStatus.Failed;
            task.CompletedAt = DateTimeOffset.Now;
            task.ElapsedSeconds = taskSw.Elapsed.TotalSeconds;
            task.ErrorMessage = ex.Message;
            WriteLog("ERROR", "Transcode", $"合并失败 [{task.FileName}]: {ex.Message}");
        }
        finally
        {
            if (!string.IsNullOrEmpty(stagingDir) && Directory.Exists(stagingDir))
            {
                try { Directory.Delete(stagingDir, recursive: true); } catch { }
            }

            _activeProcesses.TryRemove(task.Id, out _);
            _taskCtsMap.TryRemove(task.Id, out _);
            UpdateSummaryText();
            NotifyTaskUpdated(task);
            QueueSnapshotReceived?.Invoke(BuildSnapshot());
        }
    }

    public Task PauseTaskAsync(string taskId, CancellationToken ct = default)
    {
        var task = FindTask(taskId);
        if (task != null && task.Status == ConversionTaskStatus.Processing &&
            _activeProcesses.TryGetValue(taskId, out var proc) && !proc.HasExited)
        {
            if (_suspendService.SuspendProcess(proc))
            {
                task.Status = ConversionTaskStatus.Paused;
                UpdateSummaryText();
                NotifyTaskUpdated(task);
                QueueSnapshotReceived?.Invoke(BuildSnapshot());
            }
        }
        return Task.CompletedTask;
    }

    public Task ResumeTaskAsync(string taskId, CancellationToken ct = default)
    {
        var task = FindTask(taskId);
        if (task != null && task.Status == ConversionTaskStatus.Paused &&
            _activeProcesses.TryGetValue(taskId, out var proc) && !proc.HasExited)
        {
            if (_suspendService.ResumeProcess(proc))
            {
                task.Status = ConversionTaskStatus.Processing;
                UpdateSummaryText();
                NotifyTaskUpdated(task);
                QueueSnapshotReceived?.Invoke(BuildSnapshot());
            }
        }
        return Task.CompletedTask;
    }

    public Task CancelTaskAsync(string taskId, CancellationToken ct = default)
    {
        if (CancelTaskCore(taskId))
        {
            UpdateSummaryText();
            QueueSnapshotReceived?.Invoke(BuildSnapshot());
        }
        return Task.CompletedTask;
    }

    private bool CancelTaskCore(string taskId)
    {
        var task = FindTask(taskId);
        if (task != null && (task.Status == ConversionTaskStatus.Processing || task.Status == ConversionTaskStatus.Paused))
        {
            if (task.Status == ConversionTaskStatus.Paused && _activeProcesses.TryGetValue(taskId, out var proc))
            {
                _suspendService.ResumeProcess(proc);
            }
            if (_taskCtsMap.TryGetValue(taskId, out var cts))
            {
                cts.Cancel();
            }
            task.Status = ConversionTaskStatus.Cancelled;
            NotifyTaskUpdated(task);
            return true;
        }
        return false;
    }

    public async Task PauseAllAsync(CancellationToken ct = default)
    {
        List<string> ids;
        lock (_tasksLock)
        {
            ids = _tasks.Where(t => t.Status == ConversionTaskStatus.Processing).Select(t => t.Id).ToList();
        }
        foreach (var id in ids) await PauseTaskAsync(id, ct);
        _isAllPaused = true;
        _statusSummary = "所有活动转码任务已挂起暂停";
        QueueSnapshotReceived?.Invoke(BuildSnapshot());
    }

    public async Task ResumeAllAsync(CancellationToken ct = default)
    {
        List<string> ids;
        lock (_tasksLock)
        {
            ids = _tasks.Where(t => t.Status == ConversionTaskStatus.Paused).Select(t => t.Id).ToList();
        }
        foreach (var id in ids) await ResumeTaskAsync(id, ct);
        _isAllPaused = false;
        _statusSummary = "转码任务已恢复执行";
        QueueSnapshotReceived?.Invoke(BuildSnapshot());
    }

    public async Task CancelAllAsync(CancellationToken ct = default)
    {
        _queueCts?.Cancel();
        List<string> ids;
        lock (_tasksLock)
        {
            ids = _tasks.Where(t => t.Status == ConversionTaskStatus.Processing || t.Status == ConversionTaskStatus.Paused)
                        .Select(t => t.Id).ToList();
        }
        foreach (var id in ids) await CancelTaskAsync(id, ct);
        _isRunning = false;
        _isAllPaused = false;
        _statusSummary = "已终止全部转换任务";
        QueueSnapshotReceived?.Invoke(BuildSnapshot());
    }

    public async Task RemoveTaskAsync(string taskId, CancellationToken ct = default)
    {
        await CancelTaskAsync(taskId, ct);
        lock (_tasksLock)
        {
            _tasks.RemoveAll(t => t.Id == taskId);
        }
        UpdateSummaryText();
        QueueSnapshotReceived?.Invoke(BuildSnapshot());
    }

    public Task<QueueSnapshotDto> RemoveTasksAsync(IReadOnlyList<string> taskIds, CancellationToken ct = default)
    {
        if (taskIds == null || taskIds.Count == 0)
        {
            return Task.FromResult(BuildSnapshot());
        }

        foreach (var id in taskIds)
        {
            CancelTaskCore(id);
        }

        var idSet = new HashSet<string>(taskIds, StringComparer.Ordinal);
        int removed;
        lock (_tasksLock)
        {
            removed = _tasks.RemoveAll(t => idSet.Contains(t.Id));
        }

        if (removed > 0)
        {
            WriteLog("INFO", "Queue", $"已批量删除所选的 {removed} 个任务");
        }

        UpdateSummaryText();
        var snapshot = BuildSnapshot();
        QueueSnapshotReceived?.Invoke(snapshot);
        return Task.FromResult(snapshot);
    }

    public Task ClearCompletedAsync(CancellationToken ct = default)
    {
        int removed;
        lock (_tasksLock)
        {
            removed = _tasks.RemoveAll(t =>
                t.Status == ConversionTaskStatus.Completed ||
                t.Status == ConversionTaskStatus.Skipped ||
                t.Status == ConversionTaskStatus.Cancelled ||
                t.Status == ConversionTaskStatus.Failed);
        }
        if (removed > 0)
        {
            WriteLog("INFO", "Queue", $"已清空 {removed} 个已处理任务（保留待处理及进行中任务）");
        }
        UpdateSummaryText();
        QueueSnapshotReceived?.Invoke(BuildSnapshot());
        return Task.CompletedTask;
    }

    public async Task ClearAllAsync(CancellationToken ct = default)
    {
        await CancelAllAsync(ct);
        lock (_tasksLock)
        {
            _tasks.Clear();
        }
        _globalProgress = 0;
        _batchStartedAt = null;
        _batchCompletedAt = null;
        _batchElapsedSeconds = 0;
        _priorBatchElapsedSeconds = 0;
        _lastStartRequest = null;
        UpdateSummaryText();
        QueueSnapshotReceived?.Invoke(BuildSnapshot());
        PersistQueueStateSync(wasRunningOverride: false);
    }

    public Task CancelImportAsync(CancellationToken ct = default)
    {
        CancellationTokenSource? toCancel;
        lock (_importLock)
        {
            toCancel = _importCts;
        }
        try { toCancel?.Cancel(); } catch { }

        _isImporting = false;
        _importProgress = 0;
        _importStatusText = string.Empty;
        _statusSummary = "已取消文件导入";
        WriteLog("WARN", "Import", "用户主动取消了当前文件导入");
        QueueSnapshotReceived?.Invoke(BuildSnapshot());
        return Task.CompletedTask;
    }

    private CancellationTokenSource CreateImportCts(CancellationToken externalCt)
    {
        var linked = CancellationTokenSource.CreateLinkedTokenSource(externalCt);
        lock (_importLock)
        {
            _importCts = linked;
        }
        return linked;
    }

    private void ReleaseImportCts(CancellationTokenSource linked)
    {
        lock (_importLock)
        {
            if (ReferenceEquals(_importCts, linked))
            {
                _importCts = null;
            }
        }
    }

    public Task<QueueSnapshotDto> SetMaxConcurrentTasksAsync(int maxConcurrentTasks, CancellationToken ct = default)
    {
        int clamped = Math.Clamp(maxConcurrentTasks, 1, 8);
        Volatile.Write(ref _maxConcurrentTasks, clamped);

        var settings = _settingsService.LoadSettings();
        if (settings.MaxConcurrentTasks != clamped)
        {
            settings.MaxConcurrentTasks = clamped;
            _settingsService.SaveSettings(settings);
        }

        WriteLog("INFO", "Queue", $"批量同时处理数已调整为 {clamped} 个" + (_isRunning ? " (实时生效)" : string.Empty));
        SignalWorkerDispatcher();

        UpdateSummaryText();
        var snapshot = BuildSnapshot();
        QueueSnapshotReceived?.Invoke(snapshot);
        return Task.FromResult(snapshot);
    }

    public Task<QueueSnapshotDto> ReorderTasksAsync(IReadOnlyList<string> taskIds, CancellationToken ct = default)
    {
        lock (_tasksLock)
        {
            ApplyTaskOrderLocked(taskIds);
        }

        var snapshot = BuildSnapshot();
        QueueSnapshotReceived?.Invoke(snapshot);
        return Task.FromResult(snapshot);
    }

    private void ApplyTaskOrderLocked(IReadOnlyList<string> orderedIds)
    {
        if (orderedIds.Count == 0 || _tasks.Count <= 1) return;

        var orderRank = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < orderedIds.Count; i++)
        {
            orderRank.TryAdd(orderedIds[i], i);
        }

        var reordered = _tasks
            .Select((task, originalIdx) => (Task: task, Rank: orderRank.TryGetValue(task.Id, out int r) ? r : orderedIds.Count + originalIdx))
            .OrderBy(x => x.Rank)
            .Select(x => x.Task)
            .ToList();

        _tasks.Clear();
        _tasks.AddRange(reordered);
    }

    public Task RefreshPendingTasksAsync(ConversionProfile profile, bool saveToSource, string? outputDir, CancellationToken ct = default)
    {
        string ext = profile.Container == ContainerFormat.MP4 ? "mp4" : "mkv";
        string? targetDir = saveToSource || string.IsNullOrWhiteSpace(outputDir) ? null : outputDir;

        lock (_tasksLock)
        {
            foreach (var task in _tasks.Where(t => t.Status == ConversionTaskStatus.Ready && t.Kind != TaskKind.Merge))
            {
                task.OutputPath = GenerateTaskOutputPath(task.SourcePath, ext, targetDir, profile.OutputSuffix);
                task.CodecSummary = $"{profile.Codec} / {profile.Container}";
                task.TargetResolution = FormatResolutionDescription(profile.Resolution, profile.CustomLongEdge, task.FileInfo);
            }
        }
        QueueSnapshotReceived?.Invoke(BuildSnapshot());
        return Task.CompletedTask;
    }

    public string? GetOutputDownloadUrl(string taskId)
    {
        var task = FindTask(taskId);
        if (task != null && File.Exists(task.OutputPath))
        {
            return task.OutputPath;
        }
        return null;
    }

    public string? GetOutputFilePath(string taskId) => FindTask(taskId)?.OutputPath;

    public async Task<(Stream Stream, string FileName)?> OpenOutputDownloadAsync(string taskId, CancellationToken ct = default)
    {
        var task = FindTask(taskId);
        if (task == null || string.IsNullOrWhiteSpace(task.OutputPath)) return null;

        if (SambaService.TryParseSambaUri(task.OutputPath, out var serverId, out var shareName, out var relPath))
        {
            var server = FindSambaServer(serverId);
            if (server == null) return null;
            var stream = await _sambaService.OpenReadStreamAsync(server, shareName, relPath, ct);
            return (stream, Path.GetFileName(relPath));
        }

        if (!File.Exists(task.OutputPath)) return null;
        return (File.OpenRead(task.OutputPath), Path.GetFileName(task.OutputPath));
    }

    private async Task<string> ResolveUniqueRemoteSambaOutputAsync(
        SambaServerConfig server,
        string shareName,
        string desiredRelPath,
        CancellationToken ct)
    {
        if (!await _sambaService.FileExistsAndNonEmptyAsync(server, shareName, desiredRelPath, ct))
        {
            return desiredRelPath;
        }

        string norm = desiredRelPath.Replace('\\', '/');
        int lastSlash = norm.LastIndexOf('/');
        string dir = lastSlash > 0 ? norm.Substring(0, lastSlash) : string.Empty;
        string baseName = Path.GetFileNameWithoutExtension(norm);
        string ext = Path.GetExtension(norm);

        for (int i = 1; i < 1000; i++)
        {
            string candidateName = $"{baseName}_{i}{ext}";
            string candidateRel = string.IsNullOrEmpty(dir) ? candidateName : $"{dir}/{candidateName}";
            if (!await _sambaService.FileExistsAndNonEmptyAsync(server, shareName, candidateRel, ct))
            {
                return candidateRel;
            }
        }

        return desiredRelPath;
    }

    private async Task TryDeleteSambaSourceAsync(
        TranscodeTaskDto task,
        string srcServerId,
        string srcShare,
        string srcRel,
        CancellationToken ct)
    {
        try
        {
            if (string.Equals(task.SourcePath, task.OutputPath, StringComparison.OrdinalIgnoreCase)) return;

            var srcServer = FindSambaServer(srcServerId);
            if (srcServer == null) return;

            if (SambaService.TryParseSambaUri(task.OutputPath, out var outServerId, out var outShare, out var outRel))
            {
                var outServer = FindSambaServer(outServerId);
                if (outServer == null || !await _sambaService.FileExistsAndNonEmptyAsync(outServer, outShare, outRel, ct))
                    return;
            }
            else if (!File.Exists(task.OutputPath) || new FileInfo(task.OutputPath).Length == 0)
            {
                return;
            }

            await _sambaService.DeleteFileAsync(srcServer, srcShare, srcRel, ct);
            task.SourceDeleted = true;
        }
        catch { }
    }

    private TranscodeTaskDto? FindTask(string taskId)
    {
        lock (_tasksLock)
        {
            return _tasks.FirstOrDefault(t => t.Id == taskId);
        }
    }

    private static void TryDeleteSourceFile(TranscodeTaskDto task)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(task.SourcePath) || string.IsNullOrWhiteSpace(task.OutputPath))
                return;

            string fullSource = Path.GetFullPath(task.SourcePath);
            string fullOutput = Path.GetFullPath(task.OutputPath);

            if (string.Equals(fullSource, fullOutput, StringComparison.OrdinalIgnoreCase)) return;
            if (!File.Exists(fullOutput) || new FileInfo(fullOutput).Length == 0) return;
            if (!File.Exists(fullSource)) return;

            File.Delete(fullSource);
            task.SourceDeleted = true;
        }
        catch { }
    }

    private static void ApplyProgressToDto(TranscodeTaskDto task, TranscodeProgress p)
    {
        task.Progress = p.Percentage;
        task.Fps = p.Fps;
        task.Speed = string.IsNullOrWhiteSpace(p.Speed) ? "0.0x" : p.Speed;
        task.CurrentTime = p.CurrentTime;

        if (p.Percentage > 0 && p.TotalDuration.TotalSeconds > 0 && p.CurrentTime.TotalSeconds > 0)
        {
            double remaining = p.TotalDuration.TotalSeconds - p.CurrentTime.TotalSeconds;
            if (remaining > 0)
            {
                var ts = TimeSpan.FromSeconds(remaining);
                task.Eta = ts.Hours > 0 ? $"{ts.Hours:D2}:{ts.Minutes:D2}:{ts.Seconds:D2}" : $"{ts.Minutes:D2}:{ts.Seconds:D2}";
            }
            else
            {
                task.Eta = "即将完成";
            }
        }
    }

    private void RecalculateGlobalProgress(string? latestSpeed = null)
    {
        lock (_tasksLock)
        {
            _globalProgress = _tasks.Count == 0 ? 0 : Math.Clamp(_tasks.Sum(t => t.Progress) / _tasks.Count, 0, 100);
            if (!string.IsNullOrWhiteSpace(latestSpeed))
            {
                int processing = _tasks.Count(t => t.Status == ConversionTaskStatus.Processing);
                _globalSpeed = processing > 1 ? $"{latestSpeed} ({processing}并发)" : latestSpeed;
            }
        }
    }

    private void UpdateSummaryText()
    {
        lock (_tasksLock)
        {
            int total = _tasks.Count;
            if (total == 0)
            {
                _statusSummary = "就绪 - 请添加或拖入视频文件";
                _globalProgress = 0;
                return;
            }

            int completed = _tasks.Count(t => t.Status == ConversionTaskStatus.Completed);
            int skipped = _tasks.Count(t => t.Status == ConversionTaskStatus.Skipped);
            int processing = _tasks.Count(t => t.Status == ConversionTaskStatus.Processing);
            int paused = _tasks.Count(t => t.Status == ConversionTaskStatus.Paused);
            int failed = _tasks.Count(t => t.Status == ConversionTaskStatus.Failed);

            _statusSummary = skipped > 0
                ? $"队列: {total} 个 | 完成: {completed} | 跳过: {skipped} | 处理中: {processing} | 暂停: {paused} | 失败: {failed}"
                : $"队列: {total} 个 | 完成: {completed} | 处理中: {processing} | 暂停: {paused} | 失败: {failed}";
            _globalProgress = Math.Clamp(_tasks.Sum(t => t.Progress) / total, 0, 100);
        }
    }

    private QueueSnapshotDto BuildSnapshot()
    {
        lock (_tasksLock)
        {
            double batchElapsed = _isRunning && _batchSw != null
                ? _priorBatchElapsedSeconds + _batchSw.Elapsed.TotalSeconds
                : _batchElapsedSeconds;

            var snapshot = new QueueSnapshotDto
            {
                IsRunning = _isRunning,
                IsAllPaused = _isAllPaused,
                GlobalProgress = _globalProgress,
                GlobalSpeed = _globalSpeed,
                StatusSummary = _statusSummary,
                IsImporting = _isImporting,
                ImportProgress = _importProgress,
                ImportStatusText = _importStatusText,
                BatchStartedAt = _batchStartedAt,
                BatchCompletedAt = _batchCompletedAt,
                BatchElapsedSeconds = batchElapsed,
                MaxConcurrentTasks = Volatile.Read(ref _maxConcurrentTasks),
                Tasks = _tasks.Select(CloneTask).ToList()
            };

            var utf8 = JsonSerializer.SerializeToUtf8Bytes(snapshot, VideoConverterJsonContext.Default.QueueSnapshotDto);
            Volatile.Write(ref _cachedQueueSnapshotBytes, utf8);
            Interlocked.Exchange(ref _cachedQueueSnapshotTicks, Environment.TickCount64);
            if (_enableQueuePersistence && !_isImporting && !_isShuttingDown)
            {
                SchedulePersistQueueState(snapshot);
            }
            return snapshot;
        }
    }

    public byte[] GetCachedQueueSnapshotUtf8()
    {
        var cached = Volatile.Read(ref _cachedQueueSnapshotBytes);
        if (cached != null)
        {
            long ageMs = Environment.TickCount64 - Interlocked.Read(ref _cachedQueueSnapshotTicks);
            if (!_isRunning || ageMs < 1000)
            {
                return cached;
            }
        }

        BuildSnapshot();
        return Volatile.Read(ref _cachedQueueSnapshotBytes) ?? Array.Empty<byte>();
    }

    private void NotifyTaskUpdated(TranscodeTaskDto dto)
    {
        // Keep _cachedQueueSnapshotBytes up to 1s while running so incoming /api/queue hits don't re-serialize every 500ms tick
        if (!_isRunning)
        {
            Volatile.Write(ref _cachedQueueSnapshotBytes, null);
        }
        TaskUpdated?.Invoke(CloneTask(dto));
    }

    private void NotifyEngineStatus()
    {
        EngineStatusUpdated?.Invoke(CloneEngineStatus(_engineStatus));
    }

    private static TranscodeTaskDto CloneTask(TranscodeTaskDto t) => new()
    {
        Id = t.Id,
        SourcePath = t.SourcePath,
        OutputPath = t.OutputPath,
        FileName = t.FileName,
        FileInfo = t.FileInfo,
        OutputSizeBytes = t.OutputSizeBytes,
        Status = t.Status,
        Progress = t.Progress,
        Fps = t.Fps,
        Speed = t.Speed,
        CurrentTime = t.CurrentTime,
        Eta = t.Eta,
        ErrorMessage = t.ErrorMessage,
        TargetResolution = t.TargetResolution,
        CodecSummary = t.CodecSummary,
        EngineBadge = t.EngineBadge,
        EngineColorHex = t.EngineColorHex,
        SourceDeleted = t.SourceDeleted,
        CanDownload = t.CanDownload,
        IsUploadedSource = t.IsUploadedSource,
        StartedAt = t.StartedAt,
        CompletedAt = t.CompletedAt,
        ElapsedSeconds = t.ElapsedSeconds
    };

    public Task<IReadOnlyList<LogEntryDto>> GetLogsAsync(CancellationToken ct = default)
    {
        lock (_logLock)
        {
            return Task.FromResult<IReadOnlyList<LogEntryDto>>(_logs.ToList());
        }
    }

    public Task ClearLogsAsync(CancellationToken ct = default)
    {
        lock (_logLock)
        {
            _logs.Clear();
        }
        WriteLog("INFO", "System", "运行日志已清空");
        return Task.CompletedTask;
    }

    public string? GetLogsDownloadUrl() => null;

    private void WriteLog(string level, string category, string message)
    {
        var entry = new LogEntryDto
        {
            Id = Guid.NewGuid().ToString("N"),
            Timestamp = DateTimeOffset.Now,
            Level = level,
            Category = category,
            Message = message
        };

        lock (_logLock)
        {
            _logs.Add(entry);
            if (_logs.Count > 500)
            {
                _logs.RemoveRange(0, _logs.Count - 500);
            }

            try
            {
                Directory.CreateDirectory(_logDir);
                string logFile = Path.Combine(_logDir, $"videoconverter-{entry.Timestamp.ToLocalTime():yyyy-MM-dd}.log");
                File.AppendAllText(logFile, $"[{entry.Timestamp.ToLocalTime():yyyy-MM-dd HH:mm:ss}] [{level}] [{category}] {message}{Environment.NewLine}");
            }
            catch { }
        }

        LogAdded?.Invoke(entry);
    }

    private static EngineStatusDto CloneEngineStatus(EngineStatusDto e) => new()
    {
        OperatingSystem = e.OperatingSystem,
        Architecture = e.Architecture,
        PlatformRid = e.PlatformRid,
        IsFFmpegAvailable = e.IsFFmpegAvailable,
        FfmpegLocation = e.FfmpegLocation,
        FfmpegVersion = e.FfmpegVersion,
        HasUpdate = e.HasUpdate,
        LatestVersion = e.LatestVersion,
        IsDownloadingFFmpeg = e.IsDownloadingFFmpeg,
        DownloadProgress = e.DownloadProgress,
        DownloadStatus = e.DownloadStatus,
        HardwareStatusSummary = e.HardwareStatusSummary,
        RecommendedVendor = e.RecommendedVendor,
        HardwareOptions = e.HardwareOptions
    };

    private static string FormatResolutionDescription(ResolutionPreset preset, int custom, VideoFileInfo? sourceInfo = null)
    {
        if (preset == ResolutionPreset.Original)
        {
            return "保持原始尺寸";
        }

        int maxLongEdge = preset == ResolutionPreset.Custom
            ? custom
            : (int)preset;

        if (sourceInfo != null && sourceInfo.Width > 0 && sourceInfo.Height > 0 &&
            Math.Max(sourceInfo.Width, sourceInfo.Height) <= maxLongEdge)
        {
            return $"保持原始 ({sourceInfo.Width}×{sourceInfo.Height})";
        }

        return preset switch
        {
            ResolutionPreset.P2160_4K => "最长边 4K (3840px)",
            ResolutionPreset.P1440_2K => "最长边 2K (2560px)",
            ResolutionPreset.P1080_FHD => "最长边 1080P (1920px)",
            ResolutionPreset.P720_HD => "最长边 720P (1280px)",
            ResolutionPreset.Custom => $"最长边 {custom}px",
            _ => "保持原始"
        };
    }

    private void InvalidateSambaCache(string serverId)
    {
        foreach (var key in _sambaBrowseCache.Keys.ToList())
        {
            if (key.StartsWith(serverId + "|", StringComparison.OrdinalIgnoreCase))
            {
                _sambaBrowseCache.TryRemove(key, out _);
            }
        }
    }

    private async Task<(VideoFileInfo Info, bool FromCache)> ProbeWithCacheAsync(string filePath, CancellationToken ct)
    {
        string key = BuildLocalProbeCacheKey(filePath);
        if (_probeCache.TryGetValue(key, out var cached))
        {
            return (CloneVideoFileInfo(cached, filePath), true);
        }

        var probed = await _ffmpegService.ProbeVideoAsync(filePath, ct);
        if (_probeCache.Count > 5000)
        {
            _probeCache.Clear();
        }
        _probeCache[key] = CloneVideoFileInfo(probed, filePath);
        return (probed, false);
    }

    private static string BuildLocalProbeCacheKey(string filePath)
    {
        try
        {
            var fi = new FileInfo(filePath);
            if (fi.Exists)
            {
                return $"{Path.GetFullPath(filePath)}|{fi.Length}|{fi.LastWriteTimeUtc.Ticks}";
            }
        }
        catch { }
        return filePath;
    }

    private static VideoFileInfo CloneVideoFileInfo(VideoFileInfo src, string filePath) => new()
    {
        FilePath = filePath,
        FileName = Path.GetFileName(filePath),
        FileSizeBytes = src.FileSizeBytes,
        Duration = src.Duration,
        Width = src.Width,
        Height = src.Height,
        VideoCodec = src.VideoCodec,
        AudioCodec = src.AudioCodec,
        FrameRate = src.FrameRate,
        BitrateKbps = src.BitrateKbps
    };

    private static string GetCacheDirectory()
    {
        string? envDir = Environment.GetEnvironmentVariable("VIDEOCONVERTER_DATA_DIR")
            ?? Environment.GetEnvironmentVariable("VIDEOCONVERTER_CONFIG_DIR");
        if (!string.IsNullOrWhiteSpace(envDir))
        {
            return envDir;
        }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "VideoConverter");
    }

    private void LoadProbeCache()
    {
        lock (_probeCacheIoLock)
        {
            try
            {
                if (!File.Exists(_probeCachePath)) return;
                string json = File.ReadAllText(_probeCachePath);
                var data = JsonSerializer.Deserialize<Dictionary<string, VideoFileInfo>>(json);
                if (data == null) return;
                foreach (var kv in data)
                {
                    _probeCache[kv.Key] = kv.Value;
                }
            }
            catch { }
        }
    }

    private void SaveProbeCache()
    {
        lock (_probeCacheIoLock)
        {
            try
            {
                string? dir = Path.GetDirectoryName(_probeCachePath);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }
                var snapshot = _probeCache.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase);
                string json = JsonSerializer.Serialize(snapshot);
                File.WriteAllText(_probeCachePath, json);
            }
            catch { }
        }
    }

    private void LoadQueueState()
    {
        lock (_queuePersistIoLock)
        {
            try
            {
                if (!File.Exists(_queueStatePath)) return;
                byte[] jsonBytes = File.ReadAllBytes(_queueStatePath);

                QueueSnapshotDto? saved = null;
                bool wasRunning = false;
                StartQueueRequest? lastReq = null;

                var persisted = JsonSerializer.Deserialize(jsonBytes, VideoConverterJsonContext.Default.PersistedQueueState);
                if (persisted?.Snapshot?.Tasks != null && persisted.Snapshot.Tasks.Count > 0)
                {
                    saved = persisted.Snapshot;
                    wasRunning = persisted.WasRunning;
                    lastReq = persisted.LastStartRequest;
                }
                else
                {
                    saved = JsonSerializer.Deserialize(jsonBytes, VideoConverterJsonContext.Default.QueueSnapshotDto);
                }

                if (saved?.Tasks == null || saved.Tasks.Count == 0) return;

                lock (_tasksLock)
                {
                    _tasks.Clear();
                    foreach (var t in saved.Tasks)
                    {
                        if (t.Status == ConversionTaskStatus.Processing || t.Status == ConversionTaskStatus.Paused)
                        {
                            t.Status = ConversionTaskStatus.Ready;
                            t.Progress = 0;
                            t.Speed = "0.0x";
                            t.Fps = 0;
                            t.Eta = "--:--";
                        }
                        else if (t.Status == ConversionTaskStatus.Failed &&
                                 (t.EngineBadge.StartsWith("跳过", StringComparison.Ordinal) ||
                                  t.EngineBadge.StartsWith("码率", StringComparison.Ordinal)))
                        {
                            t.Status = ConversionTaskStatus.Skipped;
                            t.ErrorMessage = string.Empty;
                        }
                        _tasks.Add(t);
                    }
                    _batchStartedAt = saved.BatchStartedAt;
                    _batchCompletedAt = saved.BatchCompletedAt;
                    _batchElapsedSeconds = saved.BatchElapsedSeconds;
                    _priorBatchElapsedSeconds = wasRunning ? saved.BatchElapsedSeconds : 0;
                    _lastStartRequest = lastReq;
                    _wasRunningOnStartup = wasRunning && lastReq != null && _tasks.Any(t => t.Status == ConversionTaskStatus.Ready);
                }
                UpdateSummaryText();
            }
            catch { }
        }
    }

    public void PrepareForShutdown()
    {
        _isShuttingDown = true;
        if (_enableQueuePersistence)
        {
            PersistQueueStateSync(wasRunningOverride: _isRunning);
        }
        try { _queueCts?.Cancel(); } catch { }
        foreach (var proc in _activeProcesses.Values)
        {
            try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
        }
    }

    public async Task ResumeInterruptedQueueIfNeededAsync()
    {
        if (!_wasRunningOnStartup || _lastStartRequest == null || _isRunning) return;
        _wasRunningOnStartup = false;
        var req = _lastStartRequest;
        WriteLog("INFO", "Queue", "检测到上次重启前有未完成的转码队列，正在自动恢复转换...");
        await StartAllAsync(req);
    }

    private PersistedQueueState BuildPersistedState(QueueSnapshotDto? snapshotOverride = null, bool? wasRunningOverride = null)
    {
        QueueSnapshotDto snap;
        lock (_tasksLock)
        {
            double batchElapsed = _isRunning && _batchSw != null
                ? _priorBatchElapsedSeconds + _batchSw.Elapsed.TotalSeconds
                : _batchElapsedSeconds;

            snap = snapshotOverride ?? new QueueSnapshotDto
            {
                IsRunning = _isRunning,
                IsAllPaused = _isAllPaused,
                GlobalProgress = _globalProgress,
                GlobalSpeed = _globalSpeed,
                StatusSummary = _statusSummary,
                BatchStartedAt = _batchStartedAt,
                BatchCompletedAt = _batchCompletedAt,
                BatchElapsedSeconds = batchElapsed,
                MaxConcurrentTasks = Volatile.Read(ref _maxConcurrentTasks),
                Tasks = _tasks.Select(t =>
                {
                    var clone = CloneTask(t);
                    if (_isShuttingDown && (clone.Status == ConversionTaskStatus.Processing || clone.Status == ConversionTaskStatus.Paused))
                    {
                        clone.Status = ConversionTaskStatus.Ready;
                        clone.Progress = 0;
                        clone.Speed = "0.0x";
                        clone.Fps = 0;
                        clone.Eta = "--:--";
                    }
                    return clone;
                }).ToList()
            };
        }

        return new PersistedQueueState
        {
            Snapshot = snap,
            WasRunning = wasRunningOverride ?? _isRunning,
            LastStartRequest = _lastStartRequest
        };
    }

    private void PersistQueueStateSync(bool? wasRunningOverride = null)
    {
        if (!_enableQueuePersistence) return;
        try
        {
            var state = BuildPersistedState(wasRunningOverride: wasRunningOverride);
            byte[] utf8 = JsonSerializer.SerializeToUtf8Bytes(state, VideoConverterJsonContext.Default.PersistedQueueState);
            WriteQueueStateBytes(utf8);
        }
        catch { }
    }

    private void WriteQueueStateBytes(byte[] utf8Bytes)
    {
        lock (_queuePersistIoLock)
        {
            try
            {
                string? dir = Path.GetDirectoryName(_queueStatePath);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }
                string tmp = _queueStatePath + ".tmp";
                File.WriteAllBytes(tmp, utf8Bytes);
                File.Move(tmp, _queueStatePath, overwrite: true);
            }
            catch { }
        }
    }

    private void SchedulePersistQueueState(QueueSnapshotDto snapshot)
    {
        long nowTicks = Environment.TickCount64;
        long prevTicks = Interlocked.Read(ref _lastQueuePersistTicks);
        if (_isRunning && nowTicks - prevTicks < 5000)
        {
            return;
        }
        Interlocked.Exchange(ref _lastQueuePersistTicks, nowTicks);

        var state = BuildPersistedState(snapshotOverride: snapshot);
        byte[] utf8Bytes = JsonSerializer.SerializeToUtf8Bytes(state, VideoConverterJsonContext.Default.PersistedQueueState);
        _ = Task.Run(() => WriteQueueStateBytes(utf8Bytes));
    }
}
