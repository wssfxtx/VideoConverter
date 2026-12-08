using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using VideoConverter.Models;
using VideoConverter.Services;
using VideoConverter.ViewModels;
using Xunit;

namespace VideoConverter.Tests;

internal sealed class NoopPlatformFileActions : IPlatformFileActions
{
    public Task<IReadOnlyList<PickedInputFile>> PickVideoFilesAsync() => Task.FromResult<IReadOnlyList<PickedInputFile>>(Array.Empty<PickedInputFile>());
    public Task<IReadOnlyList<string>> PickLocalFoldersAsync() => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
    public Task<string?> PickOutputDirectoryAsync() => Task.FromResult<string?>(null);
    public Task<string?> PickFFmpegExecutableAsync() => Task.FromResult<string?>(null);
    public Task OpenOrDownloadOutputAsync(string taskId, string outputPath) => Task.CompletedTask;
}

public class ServiceTests
{
    private static (MainViewModel Vm, LocalTranscodeBackend Backend) CreateTestViewModel(
        IAppSettingsService? settingsService = null,
        IEnumerable<string>? mediaRoots = null)
    {
        var resolution = new ResolutionService();
        var backend = new LocalTranscodeBackend(
            new HardwareDetectionService(),
            new FFmpegService(resolution),
            new FileDiscoveryService(),
            new ProcessSuspendService(),
            new FFmpegUpdateService(),
            allowedMediaRoots: mediaRoots);

        var vm = new MainViewModel(
            backend,
            new NoopPlatformFileActions(),
            settingsService ?? new AppSettingsService(Path.Combine(Path.GetTempPath(), $"test_settings_{Guid.NewGuid():N}.json")),
            autoInitialize: false);

        return (vm, backend);
    }

    private static string ResolveSampleVideoPath()
    {
        string[] candidates =
        {
            Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "sample_test.mp4"),
            Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "sample_test.mp4"),
            Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "sample_test.mp4"),
            Path.Combine(Environment.CurrentDirectory, "sample_test.mp4"),
            @"D:\Projects\VideoConverter\sample_test.mp4"
        };

        foreach (var c in candidates)
        {
            if (File.Exists(c)) return Path.GetFullPath(c);
        }

        return candidates[^1];
    }

    [Fact]
    public void ConversionProfile_MergeVideos_DefaultsFalse()
    {
        Assert.False(new ConversionProfile().MergeVideos);
    }

    [Fact]
    public void FFmpegService_GetLowestResolution_SelectsSmallestAreaAndEvenDimensions()
    {
        var infos = new List<VideoFileInfo>
        {
            new() { Width = 1920, Height = 1080 },
            new() { Width = 854, Height = 481 },
            new() { Width = 1280, Height = 720 }
        };

        var (width, height) = FFmpegService.GetLowestResolution(infos);

        Assert.Equal(854, width);
        Assert.Equal(480, height);
    }

    [Fact]
    public void FFmpegService_BuildConcatListContent_EscapesPaths()
    {
        string content = FFmpegService.BuildConcatListContent(new[]
        {
            @"D:\vids\a'b.mp4",
            "/tmp/b.mp4"
        });

        Assert.Contains("file 'D:/vids/a'\\''b.mp4'", content);
        Assert.Contains("file '/tmp/b.mp4'", content);
    }

    [Fact]
    public void ResolutionService_BuildScaleFilter_ReturnsExpectedFilter()
    {
        var service = new ResolutionService();

        Assert.Empty(service.BuildScaleFilter(0));

        string filter1080 = service.BuildScaleFilter(1920);
        Assert.Contains("min(iw,1920)", filter1080);
        Assert.Contains("min(ih,1920)", filter1080);
        Assert.Contains("-2", filter1080);
    }

    [Theory]
    [InlineData(3840, 2160, 1920, 1920, 1080)]
    [InlineData(1920, 1080, 1280, 1280, 720)]
    [InlineData(1080, 1920, 1280, 720, 1280)]
    [InlineData(800, 600, 1920, 800, 600)]
    public void ResolutionService_CalculateResolution_ScalesEvenly(
        int origW, int origH, int maxEdge, int expectedW, int expectedH)
    {
        var service = new ResolutionService();
        var (w, h) = service.CalculateResolution(origW, origH, maxEdge);

        Assert.Equal(expectedW, w);
        Assert.Equal(expectedH, h);
        Assert.True(w % 2 == 0, "Width must be even");
        Assert.True(h % 2 == 0, "Height must be even");
    }

    [Fact]
    public void FileDiscoveryService_DetectsValidVideoExtensions()
    {
        var service = new FileDiscoveryService();

        Assert.True(service.IsSupportedVideoFile("test.mp4"));
        Assert.True(service.IsSupportedVideoFile("movie.MKV"));
        Assert.True(service.IsSupportedVideoFile("clip.mov"));
        Assert.True(service.IsSupportedVideoFile("stream.ts"));
        Assert.True(service.IsSupportedVideoFile("old.avi"));
        Assert.False(service.IsSupportedVideoFile("image.png"));
        Assert.False(service.IsSupportedVideoFile("audio.mp3"));
        Assert.False(service.IsSupportedVideoFile("document.pdf"));
    }

    [Theory]
    [InlineData(ContainerFormat.MP4, "wmav2", false)]
    [InlineData(ContainerFormat.MP4, "WMAV1", false)]
    [InlineData(ContainerFormat.MP4, "wmapro", false)]
    [InlineData(ContainerFormat.MP4, "dts", false)]
    [InlineData(ContainerFormat.MP4, "aac", true)]
    [InlineData(ContainerFormat.MP4, "mp3", true)]
    [InlineData(ContainerFormat.MKV, "wmav2", true)]
    public void FFmpegService_CanDirectCopyAudio_HandlesWindowsMediaAudio(
        ContainerFormat container, string sourceAudioCodec, bool expected)
    {
        var profile = new ConversionProfile { Container = container, CopyAudio = true };

        Assert.Equal(expected, FFmpegService.CanDirectCopyAudio(profile, sourceAudioCodec));
    }

    [Fact]
    public void FFmpegService_CanDirectCopyAudio_RespectsCopyAudioDisabled()
    {
        var profile = new ConversionProfile { Container = ContainerFormat.MKV, CopyAudio = false };

        Assert.False(FFmpegService.CanDirectCopyAudio(profile, "aac"));
    }

    [Theory]
    [InlineData("wmv3", true)]
    [InlineData("WMV3", true)]
    [InlineData("vc1", true)]
    [InlineData("vc-1", true)]
    [InlineData("h264", false)]
    [InlineData("", false)]
    public void FFmpegService_ShouldAvoidHardwareDecode_ForLegacyWindowsMediaVideo(
        string videoCodec, bool expected)
    {
        Assert.Equal(expected, FFmpegService.ShouldAvoidHardwareDecode(videoCodec));
    }

    [Fact]
    public void FileDiscoveryService_GenerateOutputPath_AppendsSuffix()
    {
        var service = new FileDiscoveryService();
        string tempFile = Path.Combine(Path.GetTempPath(), "sample_video.mp4");

        string output = service.GenerateOutputPath(tempFile, "mkv");
        Assert.EndsWith("sample_video_converted.mkv", output);
    }

    [Fact]
    public void HardwareDetectionService_ReturnsAllVendorsAndDefault()
    {
        var service = new HardwareDetectionService();
        var result = service.DetectHardware();

        Assert.NotNull(result);
        Assert.NotEmpty(result.Options);
        Assert.Contains(result.Options, o => o.Vendor == HardwareVendor.Auto);
        Assert.Contains(result.Options, o => o.Vendor == HardwareVendor.Nvidia);
        Assert.Contains(result.Options, o => o.Vendor == HardwareVendor.AMD);
        Assert.Contains(result.Options, o => o.Vendor == HardwareVendor.Intel);
        Assert.Contains(result.Options, o => o.Vendor == HardwareVendor.CPU);
        Assert.NotNull(result.StatusSummary);
    }

    [Fact]
    public void TaskItemViewModel_ProgressAndEta_CalculatesAccurately()
    {
        var fileInfo = new VideoFileInfo
        {
            Duration = TimeSpan.FromMinutes(2),
            Width = 1920,
            Height = 1080
        };

        var vm = new TaskItemViewModel("input.mp4", "output.mp4", fileInfo);
        Assert.Equal(ConversionTaskStatus.Ready, vm.Status);
        Assert.Equal(0, vm.Progress);

        vm.UpdateProgress(new TranscodeProgress(
            Percentage: 50.0,
            Fps: 60.0,
            Speed: "2.0x",
            CurrentTime: TimeSpan.FromMinutes(1),
            TotalDuration: TimeSpan.FromMinutes(2),
            OutputSizeBytes: 50000000
        ));

        Assert.Equal(50.0, vm.Progress);
        Assert.Equal(60.0, vm.Fps);
        Assert.Equal("2.0x", vm.Speed);
        Assert.Equal("01:00", vm.Eta);
    }

    [Fact]
    public async Task FFmpegService_GetFFmpegVersion_ReturnsValidVersion()
    {
        var service = new FFmpegService(new ResolutionService());
        string? version = await service.GetFFmpegVersionAsync();

        Assert.NotNull(version);
        Assert.NotEmpty(version);
    }

    [Fact]
    public async Task MainViewModel_AutoDetectFFmpeg_DetectsAndSetsStatus()
    {
        var (vm, _) = CreateTestViewModel();
        await vm.AutoDetectFFmpegAsync();

        Assert.True(vm.IsFFmpegAvailable);
        Assert.NotNull(vm.FfmpegLocation);
        Assert.True(File.Exists(vm.FfmpegLocation));
        Assert.Equal("#10B981", vm.FfmpegStatusColor);
        Assert.Contains("就绪", vm.FfmpegStatusBadge);
    }

    [Theory]
    [InlineData(18, VideoCodecType.H264, ResolutionPreset.P1080_FHD, "Mbps", "超高画质")]
    [InlineData(24, VideoCodecType.HEVC, ResolutionPreset.P1080_FHD, "Mbps", "平衡推荐")]
    [InlineData(32, VideoCodecType.HEVC, ResolutionPreset.P720_HD, "kbps", "极限微缩")]
    public void MainViewModel_QualityBitrate_CalculatesExpectedTiers(
        int crf, VideoCodecType codec, ResolutionPreset res, string expectedUnit, string expectedTier)
    {
        var (vm, _) = CreateTestViewModel();
        vm.QualityValue = crf;
        vm.SelectedCodec = codec;
        vm.SelectedResolution = res;

        Assert.Contains(expectedUnit, vm.EstimatedBitrate);
        Assert.Contains(expectedTier, vm.QualityTierName);
    }

    [Fact]
    public void FFmpegUpdateService_GetPlatformPackageInfo_DetectsOsAndLibs()
    {
        var service = new FFmpegUpdateService();
        var pkg = service.GetPlatformPackageInfo();

        Assert.Equal(FFmpegService.GetCurrentPlatformRid(), pkg.PlatformRid);
        Assert.False(string.IsNullOrWhiteSpace(pkg.DownloadUrl));
        if (OperatingSystem.IsWindows())
        {
            Assert.Equal("ffmpeg.exe", pkg.ExecutableName);
            Assert.Equal("zip", pkg.ArchiveType);
        }
        else if (OperatingSystem.IsLinux())
        {
            Assert.Equal("ffmpeg", pkg.ExecutableName);
            Assert.Equal("tar.xz", pkg.ArchiveType);
            Assert.True(pkg.IncludesSharedLibraries);
            Assert.Contains("libavcodec", pkg.RequiredLibraryPrefixes);
        }
    }

    [Fact]
    public async Task FFmpegUpdateService_CheckUpdate_WorksWithoutCrashing()
    {
        var service = new FFmpegUpdateService();
        var result = await service.CheckUpdateAsync("v8.0.0");

        Assert.NotNull(result);
        Assert.NotNull(result.DownloadUrl);
        if (result.LatestVersion != null)
        {
            Assert.True(result.HasUpdate);
        }
    }

    [Fact]
    public async Task FFmpegService_EndToEnd_TranscodesToHevcAndScalesResolution()
    {
        var resService = new ResolutionService();
        var ffmpegService = new FFmpegService(resService);
        string sampleInput = ResolveSampleVideoPath();

        Assert.True(File.Exists(sampleInput), $"sample_test.mp4 should exist at {sampleInput}");

        var probe = await ffmpegService.ProbeVideoAsync(sampleInput);
        Assert.Equal(1280, probe.Width);
        Assert.Equal(720, probe.Height);
        Assert.True(probe.Duration.TotalSeconds > 1);
        Assert.True(probe.EffectiveBitrateKbps > 0);
        Assert.NotEqual("--", probe.BitrateFormatted);

        string outputPath = Path.Combine(Path.GetTempPath(), $"test_transcode_{Guid.NewGuid():N}.mkv");
        var profile = new ConversionProfile
        {
            Codec = VideoCodecType.HEVC,
            Container = ContainerFormat.MKV,
            Resolution = ResolutionPreset.Custom,
            CustomLongEdge = 640,
            Acceleration = HardwareVendor.CPU,
            Quality = 28,
            CopyAudio = true
        };

        try
        {
            await ffmpegService.TranscodeAsync(
                sampleInput,
                outputPath,
                profile,
                probe,
                HardwareVendor.CPU,
                progress: null,
                onProcessStarted: null);

            Assert.True(File.Exists(outputPath), "Output file should be created");
            var outInfo = new FileInfo(outputPath);
            Assert.True(outInfo.Length > 0, "Output file must not be empty");

            var outProbe = await ffmpegService.ProbeVideoAsync(outputPath);
            Assert.Equal(640, outProbe.Width);
            Assert.Equal(360, outProbe.Height);
            Assert.Contains("hevc", outProbe.VideoCodec, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            if (File.Exists(outputPath))
            {
                try { File.Delete(outputPath); } catch { }
            }
        }
    }

    [Fact]
    public void AppSettingsService_SaveAndLoad_PersistsTheme()
    {
        string tempFile = Path.Combine(Path.GetTempPath(), $"settings_test_{Guid.NewGuid():N}.json");
        try
        {
            var service = new AppSettingsService(tempFile);
            var initial = service.LoadSettings();
            Assert.Equal("Light", initial.Theme);

            service.SaveSettings(new AppSettings { Theme = "Dark" });

            var reloaded = service.LoadSettings();
            Assert.Equal("Dark", reloaded.Theme);
        }
        finally
        {
            if (File.Exists(tempFile)) { try { File.Delete(tempFile); } catch { } }
        }
    }

    [Fact]
    public void MainViewModel_ToggleTheme_SwitchesAndSavesSettings()
    {
        string tempFile = Path.Combine(Path.GetTempPath(), $"settings_vm_test_{Guid.NewGuid():N}.json");
        try
        {
            var settingsService = new AppSettingsService(tempFile);
            var (vm, _) = CreateTestViewModel(settingsService);

            Assert.False(vm.IsDarkTheme);
            Assert.Equal("🌙", vm.ThemeIcon);
            Assert.Equal("深色", vm.ThemeText);

            vm.ToggleThemeCommand.Execute(null);
            Assert.True(vm.IsDarkTheme);
            Assert.Equal("☀️", vm.ThemeIcon);
            Assert.Equal("浅色", vm.ThemeText);

            Assert.Equal("Dark", settingsService.LoadSettings().Theme);

            vm.ToggleThemeCommand.Execute(null);
            Assert.False(vm.IsDarkTheme);
            Assert.Equal("🌙", vm.ThemeIcon);
            Assert.Equal("深色", vm.ThemeText);

            Assert.Equal("Light", settingsService.LoadSettings().Theme);
        }
        finally
        {
            if (File.Exists(tempFile)) { try { File.Delete(tempFile); } catch { } }
        }
    }

    [Fact]
    public void MainViewModel_SaveToSourceDirectory_And_UseSourceDirectoryCommand()
    {
        var (vm, _) = CreateTestViewModel();

        vm.OutputDirectory = @"C:\TestOutput";
        Assert.False(vm.SaveToSourceDirectory);

        vm.UseSourceDirectoryCommand.Execute(null);
        Assert.True(vm.SaveToSourceDirectory);
        Assert.Equal(string.Empty, vm.OutputDirectory);
        Assert.Contains("源文件同级目录", vm.OutputDirectoryPlaceholder);
    }

    [Fact]
    public void AppSettingsService_PersistsSourceDirectoryAndDeletionOptions()
    {
        string tempFile = Path.Combine(Path.GetTempPath(), $"settings_opts_test_{Guid.NewGuid():N}.json");
        try
        {
            var service = new AppSettingsService(tempFile);
            var settings = new AppSettings
            {
                Theme = "Dark",
                SaveToSourceDirectory = false,
                DeleteSourceAfterConversion = true,
                OutputDirectory = @"D:\MyVideos"
            };

            service.SaveSettings(settings);

            var loaded = service.LoadSettings();
            Assert.Equal("Dark", loaded.Theme);
            Assert.False(loaded.SaveToSourceDirectory);
            Assert.True(loaded.DeleteSourceAfterConversion);
            Assert.Equal(@"D:\MyVideos", loaded.OutputDirectory);
        }
        finally
        {
            if (File.Exists(tempFile)) { try { File.Delete(tempFile); } catch { } }
        }
    }

    [Fact]
    public async Task MainViewModel_StartAll_AutoFallsBackToCpu_WhenHardwareFails()
    {
        string sampleInput = ResolveSampleVideoPath();
        Assert.True(File.Exists(sampleInput));

        var (vm, _) = CreateTestViewModel();
        await vm.InitializeAsync();
        vm.SelectedHardware = vm.HardwareOptions.FirstOrDefault(x => x.Vendor == HardwareVendor.Nvidia);
        vm.SelectedCodec = VideoCodecType.H264;
        vm.SelectedContainer = ContainerFormat.MP4;
        vm.SelectedResolution = ResolutionPreset.P720_HD;
        vm.SkipIfSourceBitrateLower = false; // sample_test.mp4 is a tiny ~196 kbps synthetic clip

        await vm.AddVideoFilesAsync(new[] { sampleInput });
        Assert.Single(vm.Tasks);

        var task = vm.Tasks[0];
        try
        {
            await vm.StartAllAsync();

            Assert.Equal(ConversionTaskStatus.Completed, task.Status);
            Assert.Equal(100.0, task.Progress);
            Assert.Equal("显卡不兼容已切CPU软编", task.EngineBadge);
            Assert.True(File.Exists(task.OutputPath));
            Assert.True(task.OutputSizeBytes > 0);
            Assert.True(task.HasOutputSize);
            Assert.Contains("输出:", task.OutputSizeDisplay);
        }
        finally
        {
            if (File.Exists(task.OutputPath))
            {
                try { File.Delete(task.OutputPath); } catch { }
            }
        }
    }

    [Fact]
    public async Task ModeC_ServerDirectoryBrowser_EnforcesAllowedRootsAndListsVideos()
    {
        string root = Path.Combine(Path.GetTempPath(), $"vc_root_{Guid.NewGuid():N}");
        string sub = Path.Combine(root, "movies");
        Directory.CreateDirectory(sub);
        string videoFile = Path.Combine(sub, "clip.mp4");
        string txtFile = Path.Combine(sub, "readme.txt");
        File.WriteAllText(videoFile, "dummy");
        File.WriteAllText(txtFile, "ignore");

        try
        {
            var (_, backend) = CreateTestViewModel(mediaRoots: new[] { root });

            // Traversal outside root must clamp back to root
            var outsideListing = await backend.BrowseServerDirectoryAsync(Path.GetTempPath());
            Assert.Equal(Path.GetFullPath(root), outsideListing.CurrentPath);
            Assert.Single(outsideListing.Entries);
            Assert.True(outsideListing.Entries[0].IsDirectory);
            Assert.Equal("movies", outsideListing.Entries[0].Name);

            // Browsing subfolder lists only video files (ignores readme.txt)
            var subListing = await backend.BrowseServerDirectoryAsync(sub);
            Assert.Single(subListing.Entries);
            Assert.Equal("clip.mp4", subListing.Entries[0].Name);
            Assert.True(subListing.Entries[0].IsVideo);

            // Adding outside path must be rejected
            var snapshotOutside = await backend.AddServerPathsAsync(
                new[] { Path.Combine(Path.GetTempPath(), "evil.mp4") },
                new ConversionProfile(),
                saveToSource: true,
                outputDir: null);
            Assert.Empty(snapshotOutside.Tasks);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task ModeC_AddUploadedFiles_AcceptsStreamAndQueuesTask()
    {
        var (_, backend) = CreateTestViewModel();
        var picked = new PickedInputFile
        {
            FileName = "browser_upload.mp4",
            SizeBytes = 10,
            OpenReadAsync = _ => Task.FromResult<Stream>(new MemoryStream(Encoding.UTF8.GetBytes("0123456789")))
        };

        var snapshot = await backend.AddUploadedFilesAsync(
            new[] { picked },
            new ConversionProfile(),
            saveToSource: true,
            outputDir: null);

        try
        {
            Assert.Single(snapshot.Tasks);
            Assert.True(snapshot.Tasks[0].IsUploadedSource);
            Assert.EndsWith("browser_upload.mp4", snapshot.Tasks[0].SourcePath);
            Assert.True(File.Exists(snapshot.Tasks[0].SourcePath));
        }
        finally
        {
            foreach (var t in snapshot.Tasks)
            {
                if (File.Exists(t.SourcePath))
                {
                    try { File.Delete(t.SourcePath); } catch { }
                }
            }
        }
    }

    private sealed class MockSambaService : ISambaService
    {
        private readonly string _backingRoot;
        private readonly IFileDiscoveryService _discovery = new FileDiscoveryService();

        public MockSambaService(string backingRoot) => _backingRoot = backingRoot;

        private string ResolveLocal(string shareName, string relPath)
        {
            string clean = (relPath ?? string.Empty).Replace('/', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar);
            return string.IsNullOrEmpty(clean)
                ? Path.Combine(_backingRoot, shareName)
                : Path.Combine(_backingRoot, shareName, clean);
        }

        public Task<SambaConnectionTestResult> TestConnectionAsync(SambaServerConfig server, CancellationToken ct = default)
            => Task.FromResult(new SambaConnectionTestResult { Success = true, Message = "OK", Shares = new List<string> { "media" } });

        public Task<SambaDirectoryListing> BrowseDirectoryAsync(SambaServerConfig server, string? shareName, string? relativePath, CancellationToken ct = default)
        {
            string share = string.IsNullOrWhiteSpace(shareName) ? "media" : shareName;
            string dir = ResolveLocal(share, relativePath ?? string.Empty);
            var entries = Directory.EnumerateFiles(dir)
                .Where(_discovery.IsSupportedVideoFile)
                .Select(f => new SambaDirectoryEntry
                {
                    Name = Path.GetFileName(f),
                    ShareName = share,
                    RelativePath = Path.GetRelativePath(Path.Combine(_backingRoot, share), f).Replace('\\', '/'),
                    FullSambaUri = SambaService.BuildSambaUri(server.Id, share, Path.GetRelativePath(Path.Combine(_backingRoot, share), f)),
                    IsVideo = true,
                    SizeBytes = new FileInfo(f).Length
                }).ToList();
            return Task.FromResult(new SambaDirectoryListing { ServerId = server.Id, ShareName = share, Entries = entries });
        }

        public Task<IReadOnlyList<SambaDirectoryEntry>> FindVideoFilesAsync(SambaServerConfig server, string shareName, IEnumerable<string> relativePaths, bool recursive = true, CancellationToken ct = default)
        {
            var list = new List<SambaDirectoryEntry>();
            foreach (var rel in relativePaths)
            {
                string local = ResolveLocal(shareName, rel);
                foreach (var f in _discovery.FindVideoFiles(local, recursive))
                {
                    string relChild = Path.GetRelativePath(Path.Combine(_backingRoot, shareName), f).Replace('\\', '/');
                    list.Add(new SambaDirectoryEntry
                    {
                        Name = Path.GetFileName(f),
                        ShareName = shareName,
                        RelativePath = relChild,
                        FullSambaUri = SambaService.BuildSambaUri(server.Id, shareName, relChild),
                        IsVideo = true,
                        SizeBytes = new FileInfo(f).Length
                    });
                }
            }
            return Task.FromResult<IReadOnlyList<SambaDirectoryEntry>>(list);
        }

        public Task<VideoFileInfo> ProbeRemoteMetaFallbackAsync(SambaServerConfig server, string shareName, string relativePath, CancellationToken ct = default)
            => Task.FromResult(new VideoFileInfo { FileName = Path.GetFileName(relativePath) });

        public Task DownloadFileAsync(SambaServerConfig server, string shareName, string relativePath, string localDestPath, IProgress<double>? progress = null, CancellationToken ct = default)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(localDestPath)!);
            File.Copy(ResolveLocal(shareName, relativePath), localDestPath, overwrite: true);
            progress?.Report(100);
            return Task.CompletedTask;
        }

        public Task UploadFileAsync(SambaServerConfig server, string shareName, string relativePath, string localSourcePath, IProgress<double>? progress = null, CancellationToken ct = default)
        {
            string dest = ResolveLocal(shareName, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(localSourcePath, dest, overwrite: true);
            progress?.Report(100);
            return Task.CompletedTask;
        }

        public Task<bool> FileExistsAndNonEmptyAsync(SambaServerConfig server, string shareName, string relativePath, CancellationToken ct = default)
        {
            string p = ResolveLocal(shareName, relativePath);
            return Task.FromResult(File.Exists(p) && new FileInfo(p).Length > 0);
        }

        public Task DeleteFileAsync(SambaServerConfig server, string shareName, string relativePath, CancellationToken ct = default)
        {
            string p = ResolveLocal(shareName, relativePath);
            if (File.Exists(p)) File.Delete(p);
            return Task.CompletedTask;
        }

        public Task<Stream> OpenReadStreamAsync(SambaServerConfig server, string shareName, string relativePath, CancellationToken ct = default)
            => Task.FromResult<Stream>(File.OpenRead(ResolveLocal(shareName, relativePath)));
    }

    [Fact]
    public async Task Samba_MultiServerPersistence_And_EndToEndTranscode()
    {
        string smbRoot = Path.Combine(Path.GetTempPath(), $"vc_smb_{Guid.NewGuid():N}");
        string shareFolder = Path.Combine(smbRoot, "media", "clips");
        Directory.CreateDirectory(shareFolder);
        string settingsPath = Path.Combine(Path.GetTempPath(), $"vc_smb_settings_{Guid.NewGuid():N}.json");
        string remoteVideo = Path.Combine(shareFolder, "sample.mp4");
        File.Copy(ResolveSampleVideoPath(), remoteVideo, overwrite: true);

        try
        {
            var settingsService = new AppSettingsService(settingsPath);
            var resolution = new ResolutionService();
            var fileDiscovery = new FileDiscoveryService();
            var mockSmb = new MockSambaService(smbRoot);

            var backend = new LocalTranscodeBackend(
                new HardwareDetectionService(),
                new FFmpegService(resolution),
                fileDiscovery,
                new ProcessSuspendService(),
                new FFmpegUpdateService(),
                sambaService: mockSmb,
                settingsService: settingsService);

            var vm = new MainViewModel(backend, new NoopPlatformFileActions(), settingsService, autoInitialize: false);

            // Save 2 Samba servers
            var s1 = await backend.SaveSambaServerAsync(new SambaServerConfig { Name = "NAS-1", Host = "192.168.1.10", ShareName = "media" });
            var s2 = await backend.SaveSambaServerAsync(new SambaServerConfig { Name = "NAS-2", Host = "192.168.1.20", ShareName = "backup" });

            // Toggling theme must preserve Samba servers
            vm.ToggleThemeCommand.Execute(null);
            var servers = await backend.GetSambaServersAsync();
            Assert.Equal(2, servers.Count);
            Assert.Contains(servers, s => s.Id == s1.Id && s.Name == "NAS-1");
            Assert.Contains(servers, s => s.Id == s2.Id && s.Name == "NAS-2");

            // Add folder recursively from Samba NAS-1
            var snap = await backend.AddSambaPathsAsync(new AddSambaPathsRequest
            {
                ServerId = s1.Id,
                ShareName = "media",
                Paths = new List<string> { "clips" },
                Profile = new ConversionProfile
                {
                    Codec = VideoCodecType.H264,
                    Container = ContainerFormat.MP4,
                    Acceleration = HardwareVendor.CPU,
                    Quality = 28,
                    SkipIfSourceBitrateLower = false
                },
                SaveToSourceDirectory = true
            });

            Assert.Single(snap.Tasks);
            Assert.Equal($"smb://{s1.Id}/media/clips/sample.mp4", snap.Tasks[0].SourcePath);
            Assert.Equal($"smb://{s1.Id}/media/clips/sample_converted.mp4", snap.Tasks[0].OutputPath);

            // Execute transcode + upload back to Samba + delete remote source
            await backend.StartAllAsync(new StartQueueRequest
            {
                Profile = new ConversionProfile
                {
                    Codec = VideoCodecType.H264,
                    Container = ContainerFormat.MP4,
                    Acceleration = HardwareVendor.CPU,
                    Quality = 28,
                    SkipIfSourceBitrateLower = false
                },
                SaveToSourceDirectory = true,
                DeleteSourceAfterConversion = true
            });

            var after = await backend.GetQueueSnapshotAsync();
            Assert.Equal(ConversionTaskStatus.Completed, after.Tasks[0].Status);
            Assert.True(after.Tasks[0].CanDownload);
            Assert.True(after.Tasks[0].SourceDeleted);

            string expectedRemoteOut = Path.Combine(shareFolder, "sample_converted.mp4");
            Assert.True(File.Exists(expectedRemoteOut), "Converted output should be uploaded back to Samba share");
            Assert.True(new FileInfo(expectedRemoteOut).Length > 0);
            Assert.False(File.Exists(remoteVideo), "Original Samba video should be deleted when DeleteSourceAfterConversion is true");

            // Verify OpenOutputDownloadAsync streams from Samba cleanly
            var downloaded = await backend.OpenOutputDownloadAsync(after.Tasks[0].Id);
            Assert.NotNull(downloaded);
            await using (downloaded!.Value.Stream)
            {
                Assert.Equal("sample_converted.mp4", downloaded.Value.FileName);
                Assert.True(downloaded.Value.Stream.Length > 0);
            }
            Assert.True(after.Tasks[0].OutputSizeBytes > 0);
        }
        finally
        {
            try { Directory.Delete(smbRoot, recursive: true); } catch { }
            try { if (File.Exists(settingsPath)) File.Delete(settingsPath); } catch { }
        }
    }

    [Fact]
    public void MainViewModel_DefaultsToTwoMbpsProfile()
    {
        var profile = new ConversionProfile();
        Assert.Equal(27, profile.Quality);

        var (vm, _) = CreateTestViewModel();
        Assert.Equal(27, vm.QualityValue);
        Assert.Equal("1.7 ~ 2.5 Mbps", vm.EstimatedBitrate);
        Assert.Contains("2Mbps", vm.QualityTierName);
    }

    private sealed class CountingFFmpegService : IFFmpegService
    {
        public int ProbeCount { get; private set; }
        public string? CustomFFmpegPath { get; set; }
        public string? FindFFmpeg() => "ffmpeg";
        public bool IsFFmpegAvailable() => true;
        public Task<string?> GetFFmpegVersionAsync(string? ffmpegPath = null, CancellationToken ct = default) => Task.FromResult<string?>("7.0");
        public Task<VideoFileInfo> ProbeVideoAsync(string filePath, CancellationToken ct = default)
        {
            ProbeCount++;
            return Task.FromResult(new VideoFileInfo
            {
                FilePath = filePath,
                FileName = Path.GetFileName(filePath),
                FileSizeBytes = 1024,
                Duration = TimeSpan.FromSeconds(5),
                Width = 1920,
                Height = 1080
            });
        }
        public Task TranscodeAsync(string inputPath, string outputPath, ConversionProfile profile, VideoFileInfo sourceInfo, HardwareVendor activeVendor, IProgress<TranscodeProgress>? progress, Action<System.Diagnostics.Process>? onProcessStarted, CancellationToken ct = default)
            => Task.CompletedTask;
    }

    [Fact]
    public async Task LocalTranscodeBackend_CachesDirectoryListingAndReportsImportProgress()
    {
        string root = Path.Combine(Path.GetTempPath(), $"vc_cache_{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        string v1 = Path.Combine(root, "one.mp4");
        string v2 = Path.Combine(root, "two.mp4");
        File.WriteAllText(v1, "dummy1");
        File.WriteAllText(v2, "dummy2");

        var settingsPath = Path.Combine(Path.GetTempPath(), $"vc_cache_settings_{Guid.NewGuid():N}.json");
        try
        {
            var countingFfmpeg = new CountingFFmpegService();
            var backend = new LocalTranscodeBackend(
                new HardwareDetectionService(),
                countingFfmpeg,
                new FileDiscoveryService(),
                new ProcessSuspendService(),
                new FFmpegUpdateService(),
                allowedMediaRoots: new[] { root },
                settingsService: new AppSettingsService(settingsPath));

            // 1. Directory listing cache + forceRefresh
            var firstListing = await backend.BrowseServerDirectoryAsync(root);
            Assert.Equal(2, firstListing.Entries.Count);

            string v3 = Path.Combine(root, "three.mp4");
            File.WriteAllText(v3, "dummy3");

            var cachedListing = await backend.BrowseServerDirectoryAsync(root, forceRefresh: false);
            Assert.Equal(2, cachedListing.Entries.Count);

            var refreshedListing = await backend.BrowseServerDirectoryAsync(root, forceRefresh: true);
            Assert.Equal(3, refreshedListing.Entries.Count);

            // 2. Import progress snapshots emitted & probe cache reused on re-add
            var importSnapshots = new List<QueueSnapshotDto>();
            backend.QueueSnapshotReceived += snap => importSnapshots.Add(snap);

            var addedSnap = await backend.AddLocalPathsAsync(
                new[] { root },
                new ConversionProfile { SkipIfSourceBitrateLower = false },
                saveToSource: true,
                outputDir: null);

            Assert.Equal(3, addedSnap.Tasks.Count);
            Assert.Equal(3, countingFfmpeg.ProbeCount);
            Assert.Contains(importSnapshots, s => s.IsImporting);
            Assert.False(addedSnap.IsImporting);

            await backend.ClearAllAsync();
            await backend.AddLocalPathsAsync(new[] { root }, new ConversionProfile { SkipIfSourceBitrateLower = false }, saveToSource: true, outputDir: null);
            Assert.Equal(3, countingFfmpeg.ProbeCount); // Probed files served from probe cache without re-running ffprobe
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
            try { if (File.Exists(settingsPath)) File.Delete(settingsPath); } catch { }
        }
    }

    private sealed class DualGpuHardwareService : IHardwareDetectionService
    {
        public HardwareDetectionResult DetectHardware() => new()
        {
            RecommendedVendor = HardwareVendor.Intel,
            RecommendedDeviceId = "/dev/dri/renderD128",
            DetectedGpuName = "Intel UHD Graphics P630",
            StatusSummary = "已启用 Intel VAAPI 硬件加速",
            Options = new List<HardwareOption>
            {
                new() { Vendor = HardwareVendor.Auto, DeviceId = "/dev/dri/renderD128", DisplayName = "自动检测", IsDefault = true, IsDetected = true, IsEncodeSupported = true },
                new() { Vendor = HardwareVendor.Intel, DeviceId = "/dev/dri/renderD128", DisplayName = "Intel UHD Graphics P630 (/dev/dri/renderD128)", IsDetected = true, IsEncodeSupported = true },
                new() { Vendor = HardwareVendor.Intel, DeviceId = "/dev/dri/renderD129", DisplayName = "Intel Arc A380 (/dev/dri/renderD129)", IsDetected = true, IsEncodeSupported = true },
                new() { Vendor = HardwareVendor.Nvidia, DeviceId = "0", DisplayName = "NVIDIA P104-100 (GPU #0) · 不支持NVENC", IsDetected = true, IsEncodeSupported = false },
                new() { Vendor = HardwareVendor.CPU, DisplayName = "CPU 软编", IsDetected = true, IsEncodeSupported = true }
            }
        };
    }

    private sealed class CaptureDeviceFFmpegService : IFFmpegService
    {
        public ConversionProfile? CapturedProfile { get; private set; }
        public HardwareVendor CapturedVendor { get; private set; }
        public string? CustomFFmpegPath { get; set; }
        public string? FindFFmpeg() => "ffmpeg";
        public bool IsFFmpegAvailable() => true;
        public Task<string?> GetFFmpegVersionAsync(string? ffmpegPath = null, CancellationToken ct = default) => Task.FromResult<string?>("7.0");
        public Task<VideoFileInfo> ProbeVideoAsync(string filePath, CancellationToken ct = default) => Task.FromResult(new VideoFileInfo
        {
            FilePath = filePath,
            FileName = Path.GetFileName(filePath),
            FileSizeBytes = 1024,
            Duration = TimeSpan.FromSeconds(5),
            Width = 1920,
            Height = 1080,
            BitrateKbps = 5000
        });
        public Task TranscodeAsync(string inputPath, string outputPath, ConversionProfile profile, VideoFileInfo sourceInfo, HardwareVendor activeVendor, IProgress<TranscodeProgress>? progress, Action<System.Diagnostics.Process>? onProcessStarted, CancellationToken ct = default)
        {
            CapturedProfile = profile;
            CapturedVendor = activeVendor;
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task MultiGpuSelection_PassesSelectedDeviceIdToFFmpeg()
    {
        string tempVideo = Path.Combine(Path.GetTempPath(), $"gpu_sel_{Guid.NewGuid():N}.mp4");
        File.WriteAllText(tempVideo, "dummy");
        var settingsPath = Path.Combine(Path.GetTempPath(), $"gpu_settings_{Guid.NewGuid():N}.json");

        try
        {
            var captureFfmpeg = new CaptureDeviceFFmpegService();
            var backend = new LocalTranscodeBackend(
                new DualGpuHardwareService(),
                captureFfmpeg,
                new FileDiscoveryService(),
                new ProcessSuspendService(),
                new FFmpegUpdateService(),
                settingsService: new AppSettingsService(settingsPath));

            var vm = new MainViewModel(backend, new NoopPlatformFileActions(), new AppSettingsService(settingsPath), autoInitialize: false);
            await vm.InitializeAsync();

            Assert.Equal(5, vm.HardwareOptions.Count);
            Assert.Equal("无NVENC", vm.HardwareOptions.First(o => o.Vendor == HardwareVendor.Nvidia).BadgeText);

            // Pick the second Intel GPU (/dev/dri/renderD129)
            vm.SelectedHardware = vm.HardwareOptions.First(o => o.DeviceId == "/dev/dri/renderD129");
            await vm.AddVideoFilesAsync(new[] { tempVideo });
            await vm.StartAllAsync();

            Assert.NotNull(captureFfmpeg.CapturedProfile);
            Assert.Equal(HardwareVendor.Intel, captureFfmpeg.CapturedVendor);
            Assert.Equal("/dev/dri/renderD129", captureFfmpeg.CapturedProfile!.HardwareDeviceId);
        }
        finally
        {
            try { if (File.Exists(tempVideo)) File.Delete(tempVideo); } catch { }
            try { if (File.Exists(settingsPath)) File.Delete(settingsPath); } catch { }
        }
    }

    private sealed class OrderRecordingFFmpegService : IFFmpegService
    {
        public List<string> TranscodedInputs { get; } = new();
        public string? CustomFFmpegPath { get; set; }
        public string? FindFFmpeg() => "ffmpeg";
        public bool IsFFmpegAvailable() => true;
        public Task<string?> GetFFmpegVersionAsync(string? ffmpegPath = null, CancellationToken ct = default) => Task.FromResult<string?>("7.0");
        public Task<VideoFileInfo> ProbeVideoAsync(string filePath, CancellationToken ct = default)
        {
            long size = File.Exists(filePath) ? new FileInfo(filePath).Length : 0;
            return Task.FromResult(new VideoFileInfo
            {
                FilePath = filePath,
                FileName = Path.GetFileName(filePath),
                FileSizeBytes = size,
                Duration = TimeSpan.FromSeconds(5),
                Width = 1920,
                Height = 1080,
                BitrateKbps = 5000
            });
        }
        public Task TranscodeAsync(string inputPath, string outputPath, ConversionProfile profile, VideoFileInfo sourceInfo, HardwareVendor activeVendor, IProgress<TranscodeProgress>? progress, Action<System.Diagnostics.Process>? onProcessStarted, CancellationToken ct = default)
        {
            TranscodedInputs.Add(Path.GetFileName(inputPath));
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task TaskTableSort_ReordersBackendQueueAndTranscodesInSortedOrder()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"vc_sort_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        string smallFile = Path.Combine(dir, "b_small.mp4");
        string largeFile = Path.Combine(dir, "a_large.mp4");
        string midFile = Path.Combine(dir, "c_mid.mp4");
        File.WriteAllBytes(smallFile, new byte[10]);
        File.WriteAllBytes(midFile, new byte[50]);
        File.WriteAllBytes(largeFile, new byte[200]);

        var settingsPath = Path.Combine(Path.GetTempPath(), $"vc_sort_settings_{Guid.NewGuid():N}.json");
        try
        {
            var recFfmpeg = new OrderRecordingFFmpegService();
            var backend = new LocalTranscodeBackend(
                new DualGpuHardwareService(),
                recFfmpeg,
                new FileDiscoveryService(),
                new ProcessSuspendService(),
                new FFmpegUpdateService(),
                settingsService: new AppSettingsService(settingsPath));

            var vm = new MainViewModel(backend, new NoopPlatformFileActions(), new AppSettingsService(settingsPath), autoInitialize: false);
            await vm.InitializeAsync();
            await vm.AddVideoFilesAsync(new[] { smallFile, largeFile, midFile });
            Assert.Equal(3, vm.Tasks.Count);

            // 1. Sort by FileName ascending -> a_large, b_small, c_mid
            await vm.SortByColumnAsync("FileName");
            Assert.True(vm.SortAscending);
            Assert.Equal(new[] { "a_large.mp4", "b_small.mp4", "c_mid.mp4" }, vm.Tasks.Select(t => t.FileName).ToArray());

            // 2. Sort by Size ascending -> b_small (10), c_mid (50), a_large (200)
            await vm.SortByColumnAsync("Size");
            Assert.True(vm.SortAscending);
            Assert.Equal(new[] { "b_small.mp4", "c_mid.mp4", "a_large.mp4" }, vm.Tasks.Select(t => t.FileName).ToArray());

            // 3. Click Size again -> descending -> a_large (200), c_mid (50), b_small (10)
            await vm.SortByColumnAsync("Size");
            Assert.False(vm.SortAscending);
            Assert.Equal(new[] { "a_large.mp4", "c_mid.mp4", "b_small.mp4" }, vm.Tasks.Select(t => t.FileName).ToArray());

            // 4. Backend snapshot and StartAll transcoding must follow exact sorted order
            var snapshot = await backend.GetQueueSnapshotAsync();
            Assert.Equal(new[] { "a_large.mp4", "c_mid.mp4", "b_small.mp4" }, snapshot.Tasks.Select(t => t.FileName).ToArray());

            await vm.StartAllAsync();
            Assert.Equal(new[] { "a_large.mp4", "c_mid.mp4", "b_small.mp4" }, recFfmpeg.TranscodedInputs.ToArray());
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
            try { if (File.Exists(settingsPath)) File.Delete(settingsPath); } catch { }
        }
    }

    [Fact]
    public async Task ServerBrowser_SelectAllToggle_SyncsIndividualSelectionsAndSummary()
    {
        string root = Path.Combine(Path.GetTempPath(), $"vc_sel_{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(root, "sub_folder"));
        File.WriteAllText(Path.Combine(root, "video1.mp4"), "1");
        File.WriteAllText(Path.Combine(root, "video2.mp4"), "2");

        try
        {
            var (vm, _) = CreateTestViewModel(mediaRoots: new[] { root });
            await vm.NavigateServerDirectoryAsync(root);
            Assert.Equal(3, vm.ServerEntries.Count);
            Assert.False(vm.IsAllServerEntriesSelected);

            vm.IsAllServerEntriesSelected = true;
            Assert.All(vm.ServerEntries, e => Assert.True(e.IsSelected));
            Assert.Contains("3 / 3", vm.ServerSelectionSummary);

            // Uncheck one entry -> Select All becomes false automatically
            vm.ServerEntries[0].IsSelected = false;
            Assert.False(vm.IsAllServerEntriesSelected);
            Assert.Contains("2 / 3", vm.ServerSelectionSummary);

            // Toggling Select All from partial state -> selects all, then toggling false -> clears all
            vm.IsAllServerEntriesSelected = true;
            Assert.All(vm.ServerEntries, e => Assert.True(e.IsSelected));
            vm.IsAllServerEntriesSelected = false;
            Assert.All(vm.ServerEntries, e => Assert.False(e.IsSelected));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    private sealed class OutputSizeSimFFmpegService : IFFmpegService
    {
        public string? CustomFFmpegPath { get; set; }
        public string? FindFFmpeg() => "ffmpeg";
        public bool IsFFmpegAvailable() => true;
        public Task<string?> GetFFmpegVersionAsync(string? ffmpegPath = null, CancellationToken ct = default) => Task.FromResult<string?>("7.0");
        public Task<VideoFileInfo> ProbeVideoAsync(string filePath, CancellationToken ct = default) => Task.FromResult(new VideoFileInfo
        {
            FilePath = filePath,
            FileName = Path.GetFileName(filePath),
            FileSizeBytes = File.Exists(filePath) ? new FileInfo(filePath).Length : 0,
            Duration = TimeSpan.FromSeconds(5),
            Width = 1920,
            Height = 1080,
            BitrateKbps = 5000
        });
        public Task TranscodeAsync(string inputPath, string outputPath, ConversionProfile profile, VideoFileInfo sourceInfo, HardwareVendor activeVendor, IProgress<TranscodeProgress>? progress, Action<System.Diagnostics.Process>? onProcessStarted, CancellationToken ct = default)
        {
            // Simulate 50% size reduction
            long outLen = Math.Max(1, sourceInfo.FileSizeBytes / 2);
            File.WriteAllBytes(outputPath, new byte[outLen]);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task MainViewModel_ComputesTotalSourceAndOutputSizesAndSavings()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"vc_tot_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        string f1 = Path.Combine(dir, "a.mp4");
        string f2 = Path.Combine(dir, "b.mp4");
        File.WriteAllBytes(f1, new byte[2048]); // 2 KB
        File.WriteAllBytes(f2, new byte[4096]); // 4 KB

        var settingsPath = Path.Combine(Path.GetTempPath(), $"vc_tot_settings_{Guid.NewGuid():N}.json");
        try
        {
            var backend = new LocalTranscodeBackend(
                new DualGpuHardwareService(),
                new OutputSizeSimFFmpegService(),
                new FileDiscoveryService(),
                new ProcessSuspendService(),
                new FFmpegUpdateService(),
                settingsService: new AppSettingsService(settingsPath));

            var vm = new MainViewModel(backend, new NoopPlatformFileActions(), new AppSettingsService(settingsPath), autoInitialize: false);
            await vm.InitializeAsync();
            await vm.AddVideoFilesAsync(new[] { f1, f2 });

            Assert.Equal(6144, vm.TotalSourceSizeBytes);
            Assert.Equal("6.0 KB", vm.TotalSourceSizeText);
            Assert.False(vm.HasCompletedOutputSize);
            Assert.Equal("--", vm.TotalOutputSizeText);

            await vm.StartAllAsync();

            Assert.True(vm.HasCompletedOutputSize);
            Assert.Equal(3072, vm.TotalOutputSizeBytes);
            Assert.Equal("3.0 KB", vm.TotalOutputSizeText);
            Assert.Contains("3.0 KB", vm.TotalSavingsBadgeText);
            Assert.Contains("-50%", vm.TotalSavingsBadgeText);
            Assert.Contains("全部 2 个文件已完成转换", vm.TotalSizeCountNote);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
            try { if (File.Exists(settingsPath)) File.Delete(settingsPath); } catch { }
        }
    }

    private sealed class SlowProbeFFmpegService : IFFmpegService
    {
        private readonly Func<Task>? _onFirstProbe;
        private int _count;

        public SlowProbeFFmpegService(Func<Task>? onFirstProbe) => _onFirstProbe = onFirstProbe;
        public string? CustomFFmpegPath { get; set; }
        public string? FindFFmpeg() => "ffmpeg";
        public bool IsFFmpegAvailable() => true;
        public Task<string?> GetFFmpegVersionAsync(string? ffmpegPath = null, CancellationToken ct = default) => Task.FromResult<string?>("7.0");
        public async Task<VideoFileInfo> ProbeVideoAsync(string filePath, CancellationToken ct = default)
        {
            int idx = Interlocked.Increment(ref _count);
            if (idx == 1 && _onFirstProbe != null)
            {
                await _onFirstProbe();
            }
            await Task.Delay(100, ct);
            return new VideoFileInfo
            {
                FilePath = filePath,
                FileName = Path.GetFileName(filePath),
                FileSizeBytes = 1024,
                Duration = TimeSpan.FromSeconds(5),
                Width = 1920,
                Height = 1080
            };
        }
        public Task TranscodeAsync(string inputPath, string outputPath, ConversionProfile profile, VideoFileInfo sourceInfo, HardwareVendor activeVendor, IProgress<TranscodeProgress>? progress, Action<System.Diagnostics.Process>? onProcessStarted, CancellationToken ct = default)
            => Task.CompletedTask;
    }

    [Fact]
    public async Task MainViewModel_CancelImport_StopsRemainingScanCleanly()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"vc_cancel_imp_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        for (int i = 0; i < 6; i++)
        {
            File.WriteAllBytes(Path.Combine(dir, $"clip_{i}.mp4"), new byte[128]);
        }

        var settingsPath = Path.Combine(Path.GetTempPath(), $"vc_cancel_settings_{Guid.NewGuid():N}.json");
        try
        {
            var firstStarted = new TaskCompletionSource();
            var slowFfmpeg = new SlowProbeFFmpegService(() =>
            {
                firstStarted.TrySetResult();
                return Task.CompletedTask;
            });

            var backend = new LocalTranscodeBackend(
                new DualGpuHardwareService(),
                slowFfmpeg,
                new FileDiscoveryService(),
                new ProcessSuspendService(),
                new FFmpegUpdateService(),
                settingsService: new AppSettingsService(settingsPath));

            var vm = new MainViewModel(backend, new NoopPlatformFileActions(), new AppSettingsService(settingsPath), autoInitialize: false);
            await vm.InitializeAsync();

            var importTask = vm.AddVideoFilesAsync(new[] { dir });
            await firstStarted.Task;
            await vm.CancelImportCommand.ExecuteAsync(null);
            await importTask;

            Assert.False(vm.IsImportingFiles);
            Assert.True(vm.Tasks.Count < 6);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
            try { if (File.Exists(settingsPath)) File.Delete(settingsPath); } catch { }
        }
    }

    [Fact]
    public async Task VideoFileInfo_ComputesFallbackBitrate_AndSortByBitrateWorks()
    {
        // Legacy cached VideoFileInfo with BitrateKbps=0 still computes bitrate from FileSizeBytes & Duration
        var low = new VideoFileInfo { FilePath = "low.mp4", FileName = "low.mp4", FileSizeBytes = 500_000, Duration = TimeSpan.FromSeconds(10) }; // 400 kbps
        var high = new VideoFileInfo { FilePath = "high.mp4", FileName = "high.mp4", FileSizeBytes = 2_500_000, Duration = TimeSpan.FromSeconds(10), BitrateKbps = 2000 }; // 2.0 Mbps
        Assert.Equal(400, low.EffectiveBitrateKbps);
        Assert.Equal("400 kbps", low.BitrateFormatted);
        Assert.Equal("2.0 Mbps", high.BitrateFormatted);

        var (vm, backend) = CreateTestViewModel();
        await vm.InitializeAsync();

        string dir = Path.Combine(Path.GetTempPath(), $"vc_br_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        string f1 = Path.Combine(dir, "a.mp4");
        string f2 = Path.Combine(dir, "b.mp4");
        File.Copy(ResolveSampleVideoPath(), f1);
        File.WriteAllBytes(f2, new byte[1024]); // non-video / tiny dummy -> 0 bitrate

        try
        {
            vm.SkipIfSourceBitrateLower = false;
            await vm.AddVideoFilesAsync(new[] { f1, f2 });
            Assert.Equal(2, vm.Tasks.Count);

            await vm.SortByColumnAsync("Bitrate");
            Assert.Equal("b.mp4", vm.Tasks[0].FileName);
            await vm.SortByColumnAsync("Bitrate");
            Assert.Equal("a.mp4", vm.Tasks[0].FileName);
            Assert.True(vm.Tasks[0].FileInfo.EffectiveBitrateKbps > 0);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task TaskAndBatchTiming_And_RuntimeLogging_TrackExecutionLifecycle()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"vc_log_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        string v1 = Path.Combine(dir, "sample.mp4");
        File.Copy(ResolveSampleVideoPath(), v1);
        var settingsPath = Path.Combine(Path.GetTempPath(), $"vc_log_settings_{Guid.NewGuid():N}.json");

        try
        {
            var (vm, backend) = CreateTestViewModel(new AppSettingsService(settingsPath));
            var liveLogs = new List<LogEntryDto>();
            backend.LogAdded += entry => liveLogs.Add(entry);

            await vm.InitializeAsync();
            vm.SkipIfSourceBitrateLower = false; // sample_test.mp4 is a tiny ~196 kbps synthetic clip
            await vm.AddVideoFilesAsync(new[] { v1 });
            await vm.StartAllAsync();

            var task = vm.Tasks[0];
            Assert.Equal(ConversionTaskStatus.Completed, task.Status);
            Assert.NotNull(task.StartedAt);
            Assert.NotNull(task.CompletedAt);
            Assert.True(task.CompletedAt >= task.StartedAt);
            Assert.True(task.ElapsedSeconds >= 0);
            Assert.True(task.HasTiming);
            Assert.Contains("耗时", task.TimingCompactText);

            Assert.True(vm.HasBatchTiming);
            Assert.NotNull(vm.BatchStartedAt);
            Assert.NotNull(vm.BatchCompletedAt);
            Assert.True(vm.BatchElapsedSeconds >= 0);
            Assert.NotEqual("--", vm.BatchElapsedText);

            Assert.NotEmpty(liveLogs);
            Assert.Contains(liveLogs, l => l.Category == "Transcode" && l.Message.Contains("完成转码"));

            await vm.OpenLogViewerCommand.ExecuteAsync(null);
            Assert.True(vm.IsLogViewerOpen);
            Assert.NotEmpty(vm.FilteredLogEntries);

            await vm.ClearLogsCommand.ExecuteAsync(null);
            Assert.Single(vm.LogEntries); // Contains fresh "运行日志已清空" entry
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
            try { if (File.Exists(settingsPath)) File.Delete(settingsPath); } catch { }
        }
    }

    [Fact]
    public async Task LocalTranscodeBackend_QueueJsonPersistence_And_CachedUtf8Snapshot_Work()
    {
        string cacheDir = Path.Combine(Path.GetTempPath(), $"vc_qcache_{Guid.NewGuid():N}");
        string mediaDir = Path.Combine(Path.GetTempPath(), $"vc_qmedia_{Guid.NewGuid():N}");
        Directory.CreateDirectory(cacheDir);
        Directory.CreateDirectory(mediaDir);
        string video = Path.Combine(mediaDir, "queued.mp4");
        File.Copy(ResolveSampleVideoPath(), video);
        string settingsPath = Path.Combine(cacheDir, "settings.json");

        try
        {
            var backend1 = new LocalTranscodeBackend(
                new DualGpuHardwareService(),
                new OutputSizeSimFFmpegService(),
                new FileDiscoveryService(),
                new ProcessSuspendService(),
                new FFmpegUpdateService(),
                settingsService: new AppSettingsService(settingsPath),
                enableQueuePersistence: true,
                cacheDirectoryOverride: cacheDir);

            await backend1.AddLocalPathsAsync(new[] { video }, new ConversionProfile(), saveToSource: true, outputDir: null);

            byte[] cachedUtf8 = backend1.GetCachedQueueSnapshotUtf8();
            Assert.NotEmpty(cachedUtf8);
            Assert.Contains("queued.mp4", Encoding.UTF8.GetString(cachedUtf8));

            // Wait briefly for background queue_state.json flush
            string qPath = Path.Combine(cacheDir, "queue_state.json");
            for (int i = 0; i < 20 && !File.Exists(qPath); i++)
            {
                await Task.Delay(50);
            }
            Assert.True(File.Exists(qPath));

            // New backend instance with same cache dir restores queue automatically
            var backend2 = new LocalTranscodeBackend(
                new DualGpuHardwareService(),
                new OutputSizeSimFFmpegService(),
                new FileDiscoveryService(),
                new ProcessSuspendService(),
                new FFmpegUpdateService(),
                settingsService: new AppSettingsService(settingsPath),
                enableQueuePersistence: true,
                cacheDirectoryOverride: cacheDir);

            var restored = await backend2.GetQueueSnapshotAsync();
            Assert.Single(restored.Tasks);
            Assert.Equal("queued.mp4", restored.Tasks[0].FileName);
        }
        finally
        {
            try { Directory.Delete(cacheDir, recursive: true); } catch { }
            try { Directory.Delete(mediaDir, recursive: true); } catch { }
        }
    }

    private sealed class ConcurrencyGateFFmpegService : IFFmpegService
    {
        private readonly TaskCompletionSource _firstTaskStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _releaseFirstTask = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _inFlight;
        private int _maxObservedInFlight;
        private int _startedCount;

        public Task WaitFirstTaskStartedAsync() => _firstTaskStarted.Task;
        public void ReleaseBlockedTasks() => _releaseFirstTask.TrySetResult();
        public int MaxObservedInFlight => Volatile.Read(ref _maxObservedInFlight);
        public int CurrentInFlight => Volatile.Read(ref _inFlight);

        public string? CustomFFmpegPath { get; set; }
        public string? FindFFmpeg() => "ffmpeg";
        public bool IsFFmpegAvailable() => true;
        public Task<string?> GetFFmpegVersionAsync(string? ffmpegPath = null, CancellationToken ct = default) => Task.FromResult<string?>("7.0");

        public Task<VideoFileInfo> ProbeVideoAsync(string filePath, CancellationToken ct = default) => Task.FromResult(new VideoFileInfo
        {
            FilePath = filePath,
            FileName = Path.GetFileName(filePath),
            FileSizeBytes = File.Exists(filePath) ? new FileInfo(filePath).Length : 1024,
            Duration = TimeSpan.FromSeconds(5),
            Width = 1280,
            Height = 720,
            BitrateKbps = 5000
        });

        public async Task TranscodeAsync(
            string inputPath,
            string outputPath,
            ConversionProfile profile,
            VideoFileInfo sourceInfo,
            HardwareVendor activeVendor,
            IProgress<TranscodeProgress>? progress,
            Action<System.Diagnostics.Process>? onProcessStarted,
            CancellationToken ct = default)
        {
            int nowInFlight = Interlocked.Increment(ref _inFlight);
            while (true)
            {
                int prev = Volatile.Read(ref _maxObservedInFlight);
                if (nowInFlight <= prev || Interlocked.CompareExchange(ref _maxObservedInFlight, nowInFlight, prev) == prev)
                {
                    break;
                }
            }

            try
            {
                int idx = Interlocked.Increment(ref _startedCount);
                if (idx == 1)
                {
                    _firstTaskStarted.TrySetResult();
                }

                await _releaseFirstTask.Task.WaitAsync(ct);
                File.WriteAllBytes(outputPath, new byte[256]);
            }
            finally
            {
                Interlocked.Decrement(ref _inFlight);
            }
        }
    }

    [Fact]
    public async Task BatchConcurrency_DefaultsToOne_AndScalesInRealTimeWhileRunning()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"vc_conc_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        for (int i = 1; i <= 4; i++)
        {
            File.WriteAllBytes(Path.Combine(dir, $"v{i}.mp4"), new byte[1024]);
        }
        string settingsPath = Path.Combine(dir, "settings.json");

        try
        {
            var settingsService = new AppSettingsService(settingsPath);
            Assert.Equal(1, settingsService.LoadSettings().MaxConcurrentTasks);

            var gateFfmpeg = new ConcurrencyGateFFmpegService();
            var backend = new LocalTranscodeBackend(
                new DualGpuHardwareService(),
                gateFfmpeg,
                new FileDiscoveryService(),
                new ProcessSuspendService(),
                new FFmpegUpdateService(),
                settingsService: settingsService);

            var vm = new MainViewModel(backend, new NoopPlatformFileActions(), settingsService, autoInitialize: false);
            await vm.InitializeAsync();
            Assert.Equal(1, vm.MaxConcurrentTasks);

            await backend.AddLocalPathsAsync(
                Enumerable.Range(1, 4).Select(i => Path.Combine(dir, $"v{i}.mp4")),
                new ConversionProfile(),
                saveToSource: true,
                outputDir: null);

            // Start batch in background with default concurrency = 1
            var runTask = vm.StartAllAsync();
            await gateFfmpeg.WaitFirstTaskStartedAsync().WaitAsync(TimeSpan.FromSeconds(5));
            await Task.Delay(80);

            // Only 1 task should be running at default concurrency
            Assert.Equal(1, gateFfmpeg.CurrentInFlight);
            Assert.Equal(1, gateFfmpeg.MaxObservedInFlight);

            // Increase concurrency to 3 while task 1 is still running -> tasks 2 & 3 must start immediately!
            vm.MaxConcurrentTasks = 3;

            for (int i = 0; i < 40 && gateFfmpeg.CurrentInFlight < 3; i++)
            {
                await Task.Delay(25);
            }

            Assert.Equal(3, gateFfmpeg.CurrentInFlight);
            Assert.Equal(3, gateFfmpeg.MaxObservedInFlight);
            Assert.Equal(3, settingsService.LoadSettings().MaxConcurrentTasks);

            // Release all blocked tasks and wait for full queue completion
            gateFfmpeg.ReleaseBlockedTasks();
            await runTask.WaitAsync(TimeSpan.FromSeconds(5));

            var finalSnapshot = await backend.GetQueueSnapshotAsync();
            Assert.Equal(3, finalSnapshot.MaxConcurrentTasks);
            Assert.All(finalSnapshot.Tasks, t => Assert.Equal(ConversionTaskStatus.Completed, t.Status));
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task ClearCompleted_NoConfirmation_And_ClearAllConfirmationPrompt_Work()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"vc_clr_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        string f1 = Path.Combine(dir, "done.mp4");
        string f2 = Path.Combine(dir, "ready.mp4");
        File.WriteAllBytes(f1, new byte[1024]);
        File.WriteAllBytes(f2, new byte[1024]);
        string settingsPath = Path.Combine(dir, "settings.json");

        try
        {
            var settingsService = new AppSettingsService(settingsPath);
            var backend = new LocalTranscodeBackend(
                new DualGpuHardwareService(),
                new OutputSizeSimFFmpegService(),
                new FileDiscoveryService(),
                new ProcessSuspendService(),
                new FFmpegUpdateService(),
                settingsService: settingsService);

            var vm = new MainViewModel(backend, new NoopPlatformFileActions(), settingsService, autoInitialize: false);
            await vm.InitializeAsync();

            await backend.AddLocalPathsAsync(new[] { f1 }, new ConversionProfile(), saveToSource: true, outputDir: null);
            await vm.StartAllAsync(); // f1 -> Completed

            await backend.AddLocalPathsAsync(new[] { f2 }, new ConversionProfile(), saveToSource: true, outputDir: null); // f2 -> Ready
            Assert.Equal(2, vm.Tasks.Count);
            Assert.True(vm.HasProcessedTasks);

            // Clear processed tasks directly without confirmation
            await vm.ClearCompletedAsync();
            Assert.Single(vm.Tasks);
            Assert.Equal("ready.mp4", vm.Tasks[0].FileName);
            Assert.False(vm.HasProcessedTasks);

            // RequestClearAll opens confirmation modal instead of wiping immediately
            vm.RequestClearAll();
            Assert.True(vm.IsClearAllConfirmOpen);
            Assert.Single(vm.Tasks);

            // Cancelling preserves queue
            vm.CancelClearAllConfirm();
            Assert.False(vm.IsClearAllConfirmOpen);
            Assert.Single(vm.Tasks);

            // Confirming clears the remaining queue
            vm.RequestClearAll();
            await vm.ConfirmClearAllAsync();
            Assert.False(vm.IsClearAllConfirmOpen);
            Assert.Empty(vm.Tasks);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    private sealed class StubOutputPickerActions : IPlatformFileActions
    {
        private readonly string? _outputDir;
        public StubOutputPickerActions(string? outputDir) => _outputDir = outputDir;
        public Task<IReadOnlyList<PickedInputFile>> PickVideoFilesAsync() => Task.FromResult<IReadOnlyList<PickedInputFile>>(Array.Empty<PickedInputFile>());
        public Task<IReadOnlyList<string>> PickLocalFoldersAsync() => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
        public Task<string?> PickOutputDirectoryAsync() => Task.FromResult(_outputDir);
        public Task<string?> PickFFmpegExecutableAsync() => Task.FromResult<string?>(null);
        public Task OpenOrDownloadOutputAsync(string taskId, string outputPath) => Task.CompletedTask;
    }

    [Fact]
    public async Task PickOutputFolder_SelectsLocalDirOnDesktop_AndServerDirInWebMode()
    {
        string root = Path.Combine(Path.GetTempPath(), $"vc_outpick_{Guid.NewGuid():N}");
        string subDir = Path.Combine(root, "converted_out");
        Directory.CreateDirectory(subDir);
        string videoFile = Path.Combine(root, "src.mp4");
        File.WriteAllBytes(videoFile, new byte[1024]);
        string settingsPath = Path.Combine(root, "settings.json");

        try
        {
            // 1. Desktop mode: uses PickOutputDirectoryAsync even when SaveToSourceDirectory starts true
            var settingsService = new AppSettingsService(settingsPath);
            var desktopCaps = new PlatformCapabilities
            {
                SupportsLocalFilePaths = true,
                SupportsFolderPicker = true,
                SupportsServerDirectoryBrowser = false
            };
            var desktopBackend = new LocalTranscodeBackend(
                new DualGpuHardwareService(),
                new OutputSizeSimFFmpegService(),
                new FileDiscoveryService(),
                new ProcessSuspendService(),
                new FFmpegUpdateService(),
                capabilities: desktopCaps,
                allowedMediaRoots: new[] { root },
                settingsService: settingsService);

            var desktopVm = new MainViewModel(desktopBackend, new StubOutputPickerActions(subDir), settingsService, autoInitialize: false);
            await desktopVm.InitializeAsync();
            await desktopVm.AddVideoFilesAsync(new[] { videoFile });

            Assert.True(desktopVm.CanBrowseOutputDirectory);
            Assert.True(desktopVm.SaveToSourceDirectory);

            await desktopVm.PickOutputFolderAsync();
            Assert.Equal(subDir, desktopVm.OutputDirectory);
            Assert.False(desktopVm.SaveToSourceDirectory);
            Assert.StartsWith(subDir, desktopVm.Tasks[0].OutputPath, StringComparison.OrdinalIgnoreCase);

            // 2. Web / Server mode: opens server browser in output-directory picker mode
            var webCaps = new PlatformCapabilities
            {
                SupportsFolderPicker = false,
                SupportsServerDirectoryBrowser = true,
                SupportsBrowserUpload = true
            };
            var webBackend = new LocalTranscodeBackend(
                new DualGpuHardwareService(),
                new OutputSizeSimFFmpegService(),
                new FileDiscoveryService(),
                new ProcessSuspendService(),
                new FFmpegUpdateService(),
                capabilities: webCaps,
                allowedMediaRoots: new[] { root },
                settingsService: new AppSettingsService(settingsPath + ".web"));

            var webVm = new MainViewModel(webBackend, new StubOutputPickerActions(null), new AppSettingsService(settingsPath + ".web"), autoInitialize: false);
            await webVm.InitializeAsync();
            Assert.True(webVm.CanBrowseOutputDirectory);
            Assert.True(webVm.SaveToSourceDirectory);

            await webVm.PickOutputFolderAsync();
            Assert.True(webVm.IsServerBrowserOpen);
            Assert.True(webVm.IsPickingServerOutputDirectory);

            // Navigate into converted_out and confirm as output directory
            var subEntry = webVm.ServerEntries.First(e => e.IsDirectory && e.Name == "converted_out");
            await webVm.OpenServerEntryAsync(subEntry);
            Assert.Equal(subDir, webVm.PreviewServerOutputDirectory);

            webVm.ConfirmServerOutputDirectory();
            Assert.False(webVm.IsServerBrowserOpen);
            Assert.False(webVm.IsPickingServerOutputDirectory);
            Assert.Equal(subDir, webVm.OutputDirectory);
            Assert.False(webVm.SaveToSourceDirectory);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task TaskList_MultiSelect_SelectAll_InvertSelection_And_RemoveSelected_Work()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"vc_msel_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        var files = new[] { "a.mp4", "b.mp4", "c.mp4" }
            .Select(n => Path.Combine(dir, n))
            .ToArray();
        foreach (var f in files) File.WriteAllBytes(f, new byte[512]);
        string settingsPath = Path.Combine(dir, "settings.json");

        try
        {
            var settingsService = new AppSettingsService(settingsPath);
            var backend = new LocalTranscodeBackend(
                new DualGpuHardwareService(),
                new OutputSizeSimFFmpegService(),
                new FileDiscoveryService(),
                new ProcessSuspendService(),
                new FFmpegUpdateService(),
                settingsService: settingsService);

            var vm = new MainViewModel(backend, new NoopPlatformFileActions(), settingsService, autoInitialize: false);
            await vm.InitializeAsync();
            await vm.AddVideoFilesAsync(files);

            Assert.Equal(3, vm.Tasks.Count);
            Assert.False(vm.HasSelectedTasks);
            Assert.False(vm.IsAllTasksSelected);

            // Multi-select item 0 & 2
            vm.Tasks[0].IsSelected = true;
            vm.Tasks[2].IsSelected = true;
            Assert.Equal(2, vm.SelectedTaskCount);
            Assert.True(vm.HasSelectedTasks);
            Assert.False(vm.IsAllTasksSelected);
            Assert.Equal("删除所选 (2)", vm.RemoveSelectedButtonText);

            // Invert selection -> only item 1 selected
            vm.InvertTaskSelection();
            Assert.False(vm.Tasks[0].IsSelected);
            Assert.True(vm.Tasks[1].IsSelected);
            Assert.False(vm.Tasks[2].IsSelected);
            Assert.Equal(1, vm.SelectedTaskCount);

            // Select All -> all 3 selected, then Invert -> 0 selected
            vm.IsAllTasksSelected = true;
            Assert.True(vm.Tasks.All(t => t.IsSelected));
            Assert.Equal(3, vm.SelectedTaskCount);
            vm.InvertTaskSelection();
            Assert.False(vm.HasSelectedTasks);
            Assert.False(vm.IsAllTasksSelected);

            // Select item 0 and 1, then remove selected
            vm.Tasks[0].IsSelected = true;
            vm.Tasks[1].IsSelected = true;
            await vm.RemoveSelectedTasksAsync();

            Assert.Single(vm.Tasks);
            Assert.Equal("c.mp4", vm.Tasks[0].FileName);
            Assert.False(vm.HasSelectedTasks);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    private sealed class VariableProbeFFmpegService : IFFmpegService
    {
        private readonly Dictionary<string, (int W, int H, int Kbps)> _specByName;
        public List<string> TranscodedFiles { get; } = new();

        public VariableProbeFFmpegService(Dictionary<string, (int W, int H, int Kbps)> specByName)
            => _specByName = specByName;

        public string? CustomFFmpegPath { get; set; }
        public string? FindFFmpeg() => "ffmpeg";
        public bool IsFFmpegAvailable() => true;
        public Task<string?> GetFFmpegVersionAsync(string? ffmpegPath = null, CancellationToken ct = default) => Task.FromResult<string?>("7.0");

        public Task<VideoFileInfo> ProbeVideoAsync(string filePath, CancellationToken ct = default)
        {
            string name = Path.GetFileName(filePath);
            var (w, h, kbps) = _specByName.TryGetValue(name, out var s) ? s : (1920, 1080, 5000);
            return Task.FromResult(new VideoFileInfo
            {
                FilePath = filePath,
                FileName = name,
                FileSizeBytes = File.Exists(filePath) ? new FileInfo(filePath).Length : 1024,
                Duration = TimeSpan.FromSeconds(10),
                Width = w,
                Height = h,
                BitrateKbps = kbps,
                VideoCodec = "h264"
            });
        }

        public Task TranscodeAsync(
            string inputPath,
            string outputPath,
            ConversionProfile profile,
            VideoFileInfo sourceInfo,
            HardwareVendor activeVendor,
            IProgress<TranscodeProgress>? progress,
            Action<System.Diagnostics.Process>? onProcessStarted,
            CancellationToken ct = default)
        {
            TranscodedFiles.Add(Path.GetFileName(inputPath));
            File.WriteAllBytes(outputPath, new byte[256]);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task FixedResolution_PreservesSmallerSourceResolution_And_SkipsLowerBitrateTasks()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"vc_skip_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        string smallLowBitrate = Path.Combine(dir, "small_low.mp4");   // 720p, 700 kbps (< 720p target ~1081 kbps) -> skip, preserve resolution
        string smallHighBitrate = Path.Combine(dir, "small_high.mp4"); // 720p, 3500 kbps (>= target) -> keep 720p, transcode
        string fhdLowBitrate = Path.Combine(dir, "fhd_low.mp4");       // 1080p, 1200 kbps (< 1080p target ~1965 kbps) -> skip
        foreach (var f in new[] { smallLowBitrate, smallHighBitrate, fhdLowBitrate })
        {
            File.WriteAllBytes(f, new byte[1024]);
        }
        string settingsPath = Path.Combine(dir, "settings.json");

        try
        {
            var fakeFfmpeg = new VariableProbeFFmpegService(new Dictionary<string, (int, int, int)>
            {
                ["small_low.mp4"] = (1280, 720, 700),
                ["small_high.mp4"] = (1280, 720, 3500),
                ["fhd_low.mp4"] = (1920, 1080, 1200)
            });

            var settingsService = new AppSettingsService(settingsPath);
            var backend = new LocalTranscodeBackend(
                new DualGpuHardwareService(),
                fakeFfmpeg,
                new FileDiscoveryService(),
                new ProcessSuspendService(),
                new FFmpegUpdateService(),
                settingsService: settingsService);

            var vm = new MainViewModel(backend, new NoopPlatformFileActions(), settingsService, autoInitialize: false);
            await vm.InitializeAsync();

            vm.SelectedCodec = VideoCodecType.HEVC;
            vm.QualityValue = 27;
            vm.SelectedResolution = ResolutionPreset.P1080_FHD; // fixed 1920px
            vm.DeleteSourceAfterConversion = true; // skipped sources must NEVER be deleted
            vm.SkipIfSourceBitrateLower = false; // allow all 3 into queue first to verify runtime skip guard too

            await vm.AddVideoFilesAsync(new[] { smallLowBitrate, smallHighBitrate, fhdLowBitrate });

            // Smaller source under fixed 1080P displays original preserved resolution
            var tSmallLow = vm.Tasks.First(t => t.FileName == "small_low.mp4");
            var tSmallHigh = vm.Tasks.First(t => t.FileName == "small_high.mp4");
            var tFhdLow = vm.Tasks.First(t => t.FileName == "fhd_low.mp4");
            Assert.Contains("保持原始 (1280×720)", tSmallLow.TargetResolution);
            Assert.Contains("保持原始 (1280×720)", tSmallHigh.TargetResolution);

            vm.SkipIfSourceBitrateLower = true;
            await vm.StartAllAsync();

            Assert.Equal(ConversionTaskStatus.Skipped, tSmallLow.Status);
            Assert.Equal(ConversionTaskStatus.Skipped, tFhdLow.Status);
            Assert.Equal(ConversionTaskStatus.Completed, tSmallHigh.Status);
            Assert.Equal("已跳过", tSmallLow.StatusBadgeText);
            Assert.False(tSmallLow.HasError);
            Assert.False(tSmallLow.HasTiming);

            // Status filter filters visible rows and scopes selection actions
            vm.SelectedStatusFilter = "已跳过";
            Assert.Equal(2, vm.FilteredTasks.Count);
            Assert.All(vm.FilteredTasks, t => Assert.Equal(ConversionTaskStatus.Skipped, t.Status));
            vm.IsAllTasksSelected = true;
            Assert.Equal(2, vm.SelectedTaskCount);
            vm.SelectedStatusFilter = "全部";
            Assert.Equal(3, vm.FilteredTasks.Count);

            // Only small_high.mp4 was sent to FFmpeg
            Assert.Equal(new[] { "small_high.mp4" }, fakeFfmpeg.TranscodedFiles.ToArray());

            // Skipped source files must remain intact even when DeleteSourceAfterConversion is enabled
            Assert.True(File.Exists(smallLowBitrate));
            Assert.True(File.Exists(fhdLowBitrate));
            Assert.False(tSmallLow.SourceDeleted);

            // ClearCompleted removes both Completed and Skipped processed entries
            Assert.True(vm.HasProcessedTasks);
            await vm.ClearCompletedAsync();
            Assert.Empty(vm.Tasks);
            Assert.Empty(vm.FilteredTasks);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task FFmpegService_FixedResolutionLargerThanSource_DoesNotUpscale()
    {
        string sampleInput = ResolveSampleVideoPath(); // 1280x720
        string outPath = Path.Combine(Path.GetTempPath(), $"vc_no_upscale_{Guid.NewGuid():N}.mp4");
        try
        {
            var svc = new FFmpegService(new ResolutionService());
            var probe = await svc.ProbeVideoAsync(sampleInput);
            Assert.Equal(1280, probe.Width);
            Assert.Equal(720, probe.Height);

            var profile = new ConversionProfile
            {
                Codec = VideoCodecType.H264,
                Container = ContainerFormat.MP4,
                Resolution = ResolutionPreset.P2160_4K, // fixed 3840px > 1280x720 source
                Acceleration = HardwareVendor.CPU,
                Quality = 28
            };

            await svc.TranscodeAsync(sampleInput, outPath, profile, probe, HardwareVendor.CPU, null, null);
            var outProbe = await svc.ProbeVideoAsync(outPath);
            Assert.Equal(1280, outProbe.Width);
            Assert.Equal(720, outProbe.Height);
        }
        finally
        {
            try { if (File.Exists(outPath)) File.Delete(outPath); } catch { }
        }
    }

    [Fact]
    public void ConversionTaskStatus_SkippedWireValue_PreservesLegacyFailedAndCancelledValues()
    {
        Assert.Equal(4, (int)ConversionTaskStatus.Failed);
        Assert.Equal(5, (int)ConversionTaskStatus.Cancelled);
        Assert.Equal(6, (int)ConversionTaskStatus.Skipped);
    }

    [Fact]
    public void ServerEndpointConfig_NormalizeUrl_AddsSchemeAndTrimsTrailingSlash()
    {
        Assert.Equal("http://10.0.0.4:8080", ServerEndpointConfig.NormalizeUrl("10.0.0.4:8080/"));
        Assert.Equal("https://nas.example.com:8443", ServerEndpointConfig.NormalizeUrl("  https://nas.example.com:8443/// "));
        Assert.Equal(string.Empty, ServerEndpointConfig.NormalizeUrl("   "));
    }

    [Fact]
    public async Task RemoteTranscodeBackend_SwitchBaseUrl_UpdatesConfiguredEndpoint()
    {
        await using var backend = new VideoConverter.RemoteClient.RemoteTranscodeBackend(null);
        Assert.False(backend.HasConfiguredServer);
        Assert.Null(backend.GetOutputDownloadUrl("abc"));

        await backend.SwitchBaseUrlAsync("10.0.0.4:8080/");
        Assert.True(backend.HasConfiguredServer);
        Assert.Equal("http://10.0.0.4:8080", backend.CurrentBaseUrl);
        Assert.Equal("http://10.0.0.4:8080/api/tasks/abc/download", backend.GetOutputDownloadUrl("abc"));
    }

    [Fact]
    public async Task LocalTranscodeBackend_QueuePersistence_RestoresTasksAndProgressAcrossRestart()
    {
        string tempCacheDir = Path.Combine(Path.GetTempPath(), $"vc_qpersist_{Guid.NewGuid():N}");
        string sampleInput = ResolveSampleVideoPath();
        Directory.CreateDirectory(tempCacheDir);
        try
        {
            var backend1 = new LocalTranscodeBackend(
                new HardwareDetectionService(),
                new FFmpegService(new ResolutionService()),
                new FileDiscoveryService(),
                new ProcessSuspendService(),
                new FFmpegUpdateService(),
                allowedMediaRoots: new[] { Path.GetDirectoryName(sampleInput)! },
                enableQueuePersistence: true,
                cacheDirectoryOverride: tempCacheDir);

            await backend1.AddServerPathsAsync(
                new[] { sampleInput },
                new ConversionProfile { Codec = VideoCodecType.HEVC, Container = ContainerFormat.MP4, SkipIfSourceBitrateLower = false },
                saveToSource: true,
                outputDir: null);

            backend1.PrepareForShutdown();

            var backend2 = new LocalTranscodeBackend(
                new HardwareDetectionService(),
                new FFmpegService(new ResolutionService()),
                new FileDiscoveryService(),
                new ProcessSuspendService(),
                new FFmpegUpdateService(),
                allowedMediaRoots: new[] { Path.GetDirectoryName(sampleInput)! },
                enableQueuePersistence: true,
                cacheDirectoryOverride: tempCacheDir);

            var restored = await backend2.GetQueueSnapshotAsync();
            Assert.Single(restored.Tasks);
            Assert.Equal(Path.GetFileName(sampleInput), restored.Tasks[0].FileName);
            Assert.Equal(ConversionTaskStatus.Ready, restored.Tasks[0].Status);
        }
        finally
        {
            try { if (Directory.Exists(tempCacheDir)) Directory.Delete(tempCacheDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task LocalTranscodeBackend_ImportFilters_SkipsSuffixedAndLowBitrateFiles()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"vc_import_filter_{Guid.NewGuid():N}");
        string tempCache = Path.Combine(Path.GetTempPath(), $"vc_import_cache_{Guid.NewGuid():N}");
        string sampleInput = ResolveSampleVideoPath(); // 1280x720, ~140-300 kbps
        Directory.CreateDirectory(tempDir);
        Directory.CreateDirectory(tempCache);
        try
        {
            string normalFile = Path.Combine(tempDir, "clip.mp4");
            string suffixedFile = Path.Combine(tempDir, "clip_hevc.mp4");
            File.Copy(sampleInput, normalFile);
            File.Copy(sampleInput, suffixedFile);

            var backend = new LocalTranscodeBackend(
                new HardwareDetectionService(),
                new FFmpegService(new ResolutionService()),
                new FileDiscoveryService(),
                new ProcessSuspendService(),
                new FFmpegUpdateService(),
                allowedMediaRoots: new[] { tempDir },
                cacheDirectoryOverride: tempCache);

            // 1. Suffixed file skipped; normal file with CRF 18 (high target bitrate > sample's low bitrate) also skipped
            var snapSkippedAll = await backend.AddLocalPathsAsync(
                new[] { normalFile, suffixedFile },
                new ConversionProfile
                {
                    Codec = VideoCodecType.H264,
                    Container = ContainerFormat.MP4,
                    Quality = 18,
                    OutputSuffix = "_hevc",
                    SkipIfSourceBitrateLower = true
                },
                saveToSource: true,
                outputDir: null);

            Assert.Empty(snapSkippedAll.Tasks);

            // 2. Even with SkipIfSourceBitrateLower=false, suffixed file is still skipped and normalFile gets custom _hevc suffix
            var snapLoaded = await backend.AddLocalPathsAsync(
                new[] { normalFile, suffixedFile },
                new ConversionProfile
                {
                    Codec = VideoCodecType.HEVC,
                    Container = ContainerFormat.MP4,
                    Quality = 36,
                    OutputSuffix = "_hevc",
                    SkipIfSourceBitrateLower = false
                },
                saveToSource: true,
                outputDir: null);

            Assert.Single(snapLoaded.Tasks);
            Assert.Equal("clip.mp4", snapLoaded.Tasks[0].FileName);
            Assert.EndsWith("clip_hevc_1.mp4", snapLoaded.Tasks[0].OutputPath);
        }
        finally
        {
            try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); } catch { }
            try { if (Directory.Exists(tempCache)) Directory.Delete(tempCache, recursive: true); } catch { }
        }
    }
}
