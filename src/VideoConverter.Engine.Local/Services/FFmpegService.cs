using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using VideoConverter.Models;

namespace VideoConverter.Services;

public class FFmpegService : IFFmpegService
{
    private readonly IResolutionService _resolutionService;

    public string? CustomFFmpegPath { get; set; }

    public FFmpegService(IResolutionService resolutionService)
    {
        _resolutionService = resolutionService;
    }

    public static bool CanDirectCopyAudio(ConversionProfile profile, string? sourceAudioCodec)
    {
        if (profile is null) throw new ArgumentNullException(nameof(profile));
        if (!profile.CopyAudio) return false;
        if (profile.Container != ContainerFormat.MP4) return true;
        if (string.IsNullOrWhiteSpace(sourceAudioCodec)) return true;

        string codec = sourceAudioCodec.Trim().ToLowerInvariant();
        string[] incompatiblePrefixes = { "dts", "pcm", "flac", "vorbis", "truehd", "wma" };
        foreach (string prefix in incompatiblePrefixes)
        {
            if (codec.StartsWith(prefix, StringComparison.Ordinal)) return false;
        }

        return true;
    }

    public static bool ShouldAvoidHardwareDecode(string? videoCodec)
    {
        if (string.IsNullOrWhiteSpace(videoCodec)) return false;

        return videoCodec.Trim().ToLowerInvariant() switch
        {
            "wmv1" or "wmv2" or "wmv3" or "vc1" or "vc-1" => true,
            _ => false
        };
    }

    public static string GetCurrentPlatformRid()
    {
        var arch = RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "arm64" : "x64";
        if (OperatingSystem.IsWindows()) return $"win-{arch}";
        if (OperatingSystem.IsLinux()) return $"linux-{arch}";
        if (OperatingSystem.IsMacOS()) return $"osx-{arch}";
        return $"linux-{arch}";
    }

    public string? FindFFmpeg()
    {
        string exeName = OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg";
        string rid = GetCurrentPlatformRid();

        // 1. User custom specified path
        if (!string.IsNullOrWhiteSpace(CustomFFmpegPath) && File.Exists(CustomFFmpegPath))
        {
            return CustomFFmpegPath;
        }

        // 2. Application base directory & platform subdirectories
        string[] baseCandidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, exeName),
            Path.Combine(AppContext.BaseDirectory, "ffmpeg", rid, exeName),
            Path.Combine(AppContext.BaseDirectory, "ffmpeg", "win-x64", exeName),
            Path.Combine(AppContext.BaseDirectory, "bin", exeName)
        };
        foreach (var c in baseCandidates)
        {
            if (File.Exists(c)) return c;
        }

        // 3. Current Working Directory
        try
        {
            string[] cwdCandidates = new[]
            {
                Path.Combine(Environment.CurrentDirectory, exeName),
                Path.Combine(Environment.CurrentDirectory, "ffmpeg", rid, exeName),
                Path.Combine(Environment.CurrentDirectory, "ffmpeg", "win-x64", exeName)
            };
            foreach (var c in cwdCandidates)
            {
                if (File.Exists(c)) return c;
            }
        }
        catch { }

        // 4. Project relative paths during development/testing
        string[] relBases = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "..", "..", ".."),
            Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."),
            Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..")
        };
        foreach (var rel in relBases)
        {
            try
            {
                string devFfmpeg = Path.Combine(rel, "ffmpeg", rid, exeName);
                if (File.Exists(devFfmpeg)) return Path.GetFullPath(devFfmpeg);
            }
            catch { }
        }

        // 5. Check system PATH
        string? pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (pathEnv != null)
        {
            var paths = pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
            foreach (var p in paths)
            {
                try
                {
                    string candidate = Path.Combine(p.Trim(), exeName);
                    if (File.Exists(candidate)) return candidate;
                }
                catch { }
            }
        }

        // 6. OS-specific standard install directories
        if (OperatingSystem.IsWindows())
        {
            string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);

            string[] commonPaths = new[]
            {
                Path.Combine(userProfile, "scoop", "shims", "ffmpeg.exe"),
                Path.Combine(userProfile, "scoop", "apps", "ffmpeg", "current", "bin", "ffmpeg.exe"),
                Path.Combine(localAppData, "Programs", "ffmpeg", "bin", "ffmpeg.exe"),
                @"C:\ProgramData\chocolatey\bin\ffmpeg.exe",
                @"C:\ProgramData\chocolatey\lib\ffmpeg\tools\ffmpeg\bin\ffmpeg.exe",
                Path.Combine(programFiles, "ffmpeg", "bin", "ffmpeg.exe"),
                @"C:\ffmpeg\bin\ffmpeg.exe",
                @"D:\ffmpeg\bin\ffmpeg.exe"
            };
            foreach (var path in commonPaths)
            {
                try { if (File.Exists(path)) return path; } catch { }
            }
        }
        else if (OperatingSystem.IsLinux())
        {
            string[] commonLinux = new[]
            {
                "/usr/bin/ffmpeg",
                "/usr/local/bin/ffmpeg",
                "/opt/ffmpeg/bin/ffmpeg",
                $"/app/ffmpeg/{rid}/ffmpeg"
            };
            foreach (var path in commonLinux)
            {
                try { if (File.Exists(path)) return path; } catch { }
            }
        }
        else if (OperatingSystem.IsMacOS())
        {
            string[] commonMac = new[] { "/opt/homebrew/bin/ffmpeg", "/usr/local/bin/ffmpeg" };
            foreach (var path in commonMac)
            {
                try { if (File.Exists(path)) return path; } catch { }
            }
        }

        return null;
    }

    public bool IsFFmpegAvailable() => FindFFmpeg() != null;

    private static ProcessStartInfo CreateFFmpegStartInfo(string ffmpegPath, string arguments, bool redirectStdOut = true, bool redirectStdErr = true)
    {
        var psi = new ProcessStartInfo
        {
            FileName = ffmpegPath,
            Arguments = arguments,
            RedirectStandardOutput = redirectStdOut,
            RedirectStandardError = redirectStdErr,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        // Ensure downloaded shared libraries in <ffmpegDir>/lib are visible on Linux/macOS
        if (!OperatingSystem.IsWindows())
        {
            string? dir = Path.GetDirectoryName(ffmpegPath);
            if (!string.IsNullOrEmpty(dir))
            {
                string libDir = Path.Combine(dir, "lib");
                if (Directory.Exists(libDir))
                {
                    string envVar = OperatingSystem.IsMacOS() ? "DYLD_LIBRARY_PATH" : "LD_LIBRARY_PATH";
                    string existing = Environment.GetEnvironmentVariable(envVar) ?? string.Empty;
                    psi.Environment[envVar] = string.IsNullOrEmpty(existing) ? libDir : $"{libDir}:{existing}";
                }
            }
        }

        return psi;
    }

    public async Task<string?> GetFFmpegVersionAsync(string? ffmpegPath = null, CancellationToken ct = default)
    {
        string? path = ffmpegPath ?? FindFFmpeg();
        if (path == null || !File.Exists(path)) return null;

        try
        {
            var psi = CreateFFmpegStartInfo(path, "-version");
            using var process = new Process { StartInfo = psi };
            process.Start();

            string firstLine = await process.StandardOutput.ReadLineAsync(ct) ?? string.Empty;
            await process.WaitForExitAsync(ct);

            var match = Regex.Match(firstLine, @"ffmpeg\s+version\s+([^\s]+)", RegexOptions.IgnoreCase);
            if (match.Success)
            {
                return match.Groups[1].Value;
            }

            return "已知版本";
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to get ffmpeg version: {ex.Message}");
            return null;
        }
    }

    public async Task<VideoFileInfo> ProbeVideoAsync(string filePath, CancellationToken ct = default)
    {
        var info = new VideoFileInfo
        {
            FilePath = filePath,
            FileName = Path.GetFileName(filePath),
            FileSizeBytes = File.Exists(filePath) ? new FileInfo(filePath).Length : 0
        };

        string? ffmpeg = FindFFmpeg();
        if (ffmpeg == null) return info;

        try
        {
            var psi = CreateFFmpegStartInfo(ffmpeg, $"-i \"{filePath}\" -hide_banner");
            using var process = new Process { StartInfo = psi };
            process.Start();

            string stderr = await process.StandardError.ReadToEndAsync(ct);
            await process.WaitForExitAsync(ct);

            var durationMatch = Regex.Match(stderr, @"Duration:\s*(\d{2}):(\d{2}):(\d{2})\.?(\d*)");
            if (durationMatch.Success)
            {
                int h = int.Parse(durationMatch.Groups[1].Value);
                int m = int.Parse(durationMatch.Groups[2].Value);
                int s = int.Parse(durationMatch.Groups[3].Value);
                int ms = 0;
                if (!string.IsNullOrEmpty(durationMatch.Groups[4].Value))
                {
                    string msStr = durationMatch.Groups[4].Value.PadRight(3, '0').Substring(0, 3);
                    ms = int.Parse(msStr);
                }
                info.Duration = new TimeSpan(0, h, m, s, ms);
            }

            var videoLineMatch = Regex.Match(stderr, @"Stream\s+#\d+:\d+.*Video:\s*([^\r\n]+)");
            if (videoLineMatch.Success)
            {
                string videoLine = videoLineMatch.Groups[1].Value;
                var videoMatch = Regex.Match(videoLine, @"^([a-zA-Z0-9_\-]+).*,\s*(\d{2,5})x(\d{2,5})");
                if (videoMatch.Success)
                {
                    info.VideoCodec = videoMatch.Groups[1].Value;
                    info.Width = int.Parse(videoMatch.Groups[2].Value);
                    info.Height = int.Parse(videoMatch.Groups[3].Value);
                }

                var streamBrMatch = Regex.Match(videoLine, @",\s*(\d+)\s*kb/s");
                if (streamBrMatch.Success && int.TryParse(streamBrMatch.Groups[1].Value, out int streamKbps))
                {
                    info.BitrateKbps = streamKbps;
                }
            }

            if (info.BitrateKbps <= 0)
            {
                var totalBrMatch = Regex.Match(stderr, @"bitrate:\s*(\d+)\s*kb/s");
                if (totalBrMatch.Success && int.TryParse(totalBrMatch.Groups[1].Value, out int totalKbps))
                {
                    info.BitrateKbps = totalKbps;
                }
                else if (info.FileSizeBytes > 0 && info.Duration.TotalSeconds > 0.1)
                {
                    info.BitrateKbps = (int)Math.Round(info.FileSizeBytes * 8.0 / info.Duration.TotalSeconds / 1000.0);
                }
            }

            var fpsMatch = Regex.Match(stderr, @"(\d+(\.\d+)?)\s*fps");
            if (fpsMatch.Success && double.TryParse(fpsMatch.Groups[1].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out double fps))
            {
                info.FrameRate = fps;
            }

            var audioMatch = Regex.Match(stderr, @"Stream\s+#\d+:\d+.*Audio:\s*([a-zA-Z0-9_\-]+)");
            if (audioMatch.Success)
            {
                info.AudioCodec = audioMatch.Groups[1].Value;
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Error probing video {filePath}: {ex.Message}");
        }

        return info;
    }

    public async Task TranscodeAsync(
        string inputPath,
        string outputPath,
        ConversionProfile profile,
        VideoFileInfo sourceInfo,
        HardwareVendor activeVendor,
        IProgress<TranscodeProgress>? progress,
        Action<Process>? onProcessStarted,
        CancellationToken ct = default)
    {
        string? ffmpeg = FindFFmpeg();
        if (ffmpeg == null)
        {
            throw new FileNotFoundException("未找到 FFmpeg 可执行文件，请在设置中指定或自动下载 FFmpeg 核心。");
        }

        string? outDir = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(outDir) && !Directory.Exists(outDir))
        {
            Directory.CreateDirectory(outDir);
        }

        string videoCodecArgs = BuildVideoCodecArguments(profile.Codec, activeVendor, profile.Quality, profile.HardwareDeviceId);

        string scaleFilter = string.Empty;
        bool normalizeForMerge = profile.ForcedWidth > 0 && profile.ForcedHeight > 0;
        if (normalizeForMerge)
        {
            scaleFilter = $"scale={profile.ForcedWidth}:{profile.ForcedHeight}:force_original_aspect_ratio=decrease,pad={profile.ForcedWidth}:{profile.ForcedHeight}:(ow-iw)/2:(oh-ih)/2,setsar=1,fps=30";
        }
        else if (profile.Resolution != ResolutionPreset.Original)
        {
            int maxLongEdge = profile.Resolution == ResolutionPreset.Custom
                ? profile.CustomLongEdge
                : (int)profile.Resolution;

            int sourceLongEdge = Math.Max(sourceInfo.Width, sourceInfo.Height);
            bool keepOriginalResolution = sourceInfo.Width > 0 && sourceInfo.Height > 0 && sourceLongEdge <= maxLongEdge;
            if (!keepOriginalResolution)
            {
                scaleFilter = _resolutionService.BuildScaleFilter(maxLongEdge);
            }
        }

        string filterArgs;
        if (activeVendor == HardwareVendor.AMD && OperatingSystem.IsWindows())
        {
            string amfFilter = "format=nv12,setparams=color_primaries=bt709:color_trc=bt709:colorspace=bt709";
            filterArgs = !string.IsNullOrWhiteSpace(scaleFilter)
                ? $"-vf \"{scaleFilter},{amfFilter}\""
                : $"-vf \"{amfFilter}\"";
        }
        else if (OperatingSystem.IsLinux() && (activeVendor == HardwareVendor.AMD || activeVendor == HardwareVendor.Intel))
        {
            string vaapiFilter = "format=nv12,hwupload";
            filterArgs = !string.IsNullOrWhiteSpace(scaleFilter)
                ? $"-vf \"{scaleFilter},{vaapiFilter}\""
                : $"-vf \"{vaapiFilter}\"";
        }
        else
        {
            filterArgs = string.IsNullOrWhiteSpace(scaleFilter) ? "" : $"-vf \"{scaleFilter}\"";
        }

        string audioArgs = normalizeForMerge
            ? "-c:a aac -b:a 192k -ar 48000 -ac 2"
            : CanDirectCopyAudio(profile, sourceInfo.AudioCodec)
                ? "-c:a copy"
                : "-c:a aac -b:a 192k";
        string pixelArgs = normalizeForMerge ? "-pix_fmt yuv420p" : "";

        string containerArgs = profile.Container == ContainerFormat.MP4 ? "-movflags +faststart" : "";
        string tagArgs = (profile.Codec == VideoCodecType.HEVC && profile.Container == ContainerFormat.MP4) ? "-tag:v hvc1" : "";

        string vaapiDevice = !string.IsNullOrWhiteSpace(profile.HardwareDeviceId) && profile.HardwareDeviceId.StartsWith("/dev/dri/", StringComparison.Ordinal)
            ? profile.HardwareDeviceId
            : "/dev/dri/renderD128";

        bool avoidHardwareDecode = ShouldAvoidHardwareDecode(sourceInfo.VideoCodec);
        string hwaccelArgs = (activeVendor, OperatingSystem.IsWindows(), OperatingSystem.IsLinux()) switch
        {
            (HardwareVendor.AMD, true, _) when !avoidHardwareDecode => "-hwaccel d3d11va",
            (HardwareVendor.AMD, _, true) => $"-vaapi_device {vaapiDevice}",
            (HardwareVendor.Intel, _, true) => $"-vaapi_device {vaapiDevice}",
            _ => ""
        };

        string arguments = $"-hide_banner -y -nostdin {hwaccelArgs} -i \"{inputPath}\" -map 0:v:0 -map 0:a? {videoCodecArgs} {tagArgs} {filterArgs} {pixelArgs} {audioArgs} -max_muxing_queue_size 2048 {containerArgs} -progress pipe:1 \"{outputPath}\"";

        var psi = CreateFFmpegStartInfo(ffmpeg, arguments);

        using var process = new Process { StartInfo = psi };
        process.Start();
        onProcessStarted?.Invoke(process);

        double totalMs = sourceInfo.Duration.TotalMilliseconds;
        double currentFps = 0;
        string currentSpeed = "0x";
        TimeSpan currentTime = TimeSpan.Zero;
        long totalSize = 0;

        var errorLines = new List<string>();
        var stdErrTask = Task.Run(async () =>
        {
            using var reader = process.StandardError;
            string? errLine;
            while ((errLine = await reader.ReadLineAsync(ct)) is not null)
            {
                if (!string.IsNullOrWhiteSpace(errLine))
                {
                    lock (errorLines)
                    {
                        if (errorLines.Count >= 60) errorLines.RemoveAt(0);
                        errorLines.Add(errLine);
                    }
                }
            }
        }, ct);

        try
        {
            using var reader = process.StandardOutput;
            string? line;
            while ((line = await reader.ReadLineAsync(ct)) is not null)
            {
                ct.ThrowIfCancellationRequested();

                int eqIdx = line.IndexOf('=');
                if (eqIdx > 0)
                {
                    string key = line.Substring(0, eqIdx).Trim();
                    string val = line.Substring(eqIdx + 1).Trim();

                    switch (key)
                    {
                        case "fps":
                            if (double.TryParse(val, NumberStyles.Any, CultureInfo.InvariantCulture, out double parsedFps))
                                currentFps = parsedFps;
                            break;
                        case "speed":
                            currentSpeed = val;
                            break;
                        case "total_size":
                            if (long.TryParse(val, out long size))
                                totalSize = size;
                            break;
                        case "out_time_us":
                            if (long.TryParse(val, out long us))
                            {
                                currentTime = TimeSpan.FromMilliseconds(us / 1000.0);
                                double percentage = totalMs > 0
                                    ? Math.Clamp((currentTime.TotalMilliseconds / totalMs) * 100.0, 0, 100.0)
                                    : 0;

                                progress?.Report(new TranscodeProgress(
                                    percentage,
                                    currentFps,
                                    currentSpeed,
                                    currentTime,
                                    sourceInfo.Duration,
                                    totalSize
                                ));
                            }
                            break;
                        case "progress":
                            if (val == "end")
                            {
                                if (totalMs > 0 && currentTime.TotalMilliseconds >= totalMs * 0.9)
                                {
                                    progress?.Report(new TranscodeProgress(
                                        100.0,
                                        currentFps,
                                        currentSpeed,
                                        sourceInfo.Duration,
                                        sourceInfo.Duration,
                                        totalSize
                                    ));
                                }
                            }
                            break;
                    }
                }
            }

            await process.WaitForExitAsync(ct);
            await stdErrTask;

            if (process.ExitCode != 0)
            {
                if (File.Exists(outputPath))
                {
                    try { File.Delete(outputPath); } catch { }
                }

                string errorSummary = ExtractErrorSummary(errorLines, process.ExitCode, activeVendor);
                throw new InvalidOperationException(errorSummary);
            }
        }
        catch (OperationCanceledException)
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(true);
                }
            }
            catch { }

            if (File.Exists(outputPath))
            {
                try { File.Delete(outputPath); } catch { }
            }
            throw;
        }
    }

    public static (int Width, int Height) GetLowestResolution(IReadOnlyList<VideoFileInfo> sources)
    {
        var valid = sources.Where(s => s.Width > 0 && s.Height > 0).ToList();
        if (valid.Count == 0) return (1920, 1080);

        var lowest = valid[0];
        foreach (var source in valid.Skip(1))
        {
            if ((long)source.Width * source.Height < (long)lowest.Width * lowest.Height)
            {
                lowest = source;
            }
        }

        int width = Math.Max(2, lowest.Width - lowest.Width % 2);
        int height = Math.Max(2, lowest.Height - lowest.Height % 2);
        return (width, height);
    }

    public static string BuildConcatListContent(IEnumerable<string> paths)
    {
        return string.Join(Environment.NewLine, paths.Select(path =>
        {
            string normalized = path.Replace('\\', '/').Replace("'", "'\\''");
            return $"file '{normalized}'";
        })) + Environment.NewLine;
    }

    public async Task MergeVideosAsync(
        IReadOnlyList<string> inputPaths,
        string outputPath,
        ConversionProfile profile,
        HardwareVendor activeVendor,
        IProgress<TranscodeProgress>? progress,
        Action<Process>? onProcessStarted,
        CancellationToken ct = default)
    {
        if (inputPaths == null || inputPaths.Count == 0)
        {
            throw new ArgumentException("没有可合并的视频。", nameof(inputPaths));
        }

        string? ffmpeg = FindFFmpeg();
        if (string.IsNullOrWhiteSpace(ffmpeg))
        {
            throw new InvalidOperationException("未找到 FFmpeg，无法执行视频合并。");
        }

        string? outputDir = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrWhiteSpace(outputDir))
        {
            Directory.CreateDirectory(outputDir);
        }

        string tempDir = Path.Combine(Path.GetTempPath(), "VideoConverterMerge", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);

        try
        {
            var sourceInfos = new List<VideoFileInfo>();
            foreach (string inputPath in inputPaths)
            {
                ct.ThrowIfCancellationRequested();
                sourceInfos.Add(await ProbeVideoAsync(inputPath, ct));
            }

            var (width, height) = GetLowestResolution(sourceInfos);
            string ext = profile.Container == ContainerFormat.MP4 ? ".mp4" : ".mkv";
            var normalizedProfile = new ConversionProfile
            {
                Codec = profile.Codec,
                Container = profile.Container,
                Resolution = ResolutionPreset.Original,
                CustomLongEdge = profile.CustomLongEdge,
                Acceleration = activeVendor,
                HardwareDeviceId = profile.HardwareDeviceId,
                Quality = profile.Quality,
                Preset = profile.Preset,
                CopyAudio = false,
                MergeVideos = true,
                ForcedWidth = width,
                ForcedHeight = height,
                OutputDirectory = null,
                OutputSuffix = profile.OutputSuffix,
                OverwriteExisting = true,
                SkipIfSourceBitrateLower = false
            };

            var segmentPaths = new List<string>();
            for (int i = 0; i < inputPaths.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                string segmentPath = Path.Combine(tempDir, $"segment_{i:D4}{ext}");
                segmentPaths.Add(segmentPath);

                int segmentIndex = i;
                var segmentProgress = new Progress<TranscodeProgress>(p =>
                {
                    double overall = (segmentIndex + p.Percentage / 100.0) / inputPaths.Count * 90.0;
                    progress?.Report(new TranscodeProgress(overall, p.Fps, p.Speed, p.CurrentTime, p.TotalDuration, 0));
                });

                await TranscodeAsync(inputPaths[i], segmentPath, normalizedProfile, sourceInfos[i], activeVendor, segmentProgress, onProcessStarted, ct);
            }

            string concatListPath = Path.Combine(tempDir, "concat.txt");
            File.WriteAllText(concatListPath, BuildConcatListContent(segmentPaths));

            progress?.Report(new TranscodeProgress(95, 0, "0.0x", TimeSpan.Zero, TimeSpan.Zero, 0));
            await RunConcatAsync(ffmpeg, concatListPath, outputPath, profile.Container, onProcessStarted, ct);

            long outputSize = File.Exists(outputPath) ? new FileInfo(outputPath).Length : 0;
            progress?.Report(new TranscodeProgress(100, 0, "0.0x", TimeSpan.Zero, TimeSpan.Zero, outputSize));
        }
        catch (OperationCanceledException)
        {
            if (File.Exists(outputPath))
            {
                try { File.Delete(outputPath); } catch { }
            }
            throw;
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    private async Task RunConcatAsync(
        string ffmpeg,
        string concatListPath,
        string outputPath,
        ContainerFormat container,
        Action<Process>? onProcessStarted,
        CancellationToken ct)
    {
        string containerArgs = container == ContainerFormat.MP4 ? "-movflags +faststart" : "";
        string arguments = $"-hide_banner -y -nostdin -f concat -safe 0 -i \"{concatListPath}\" -c copy {containerArgs} \"{outputPath}\"";
        var psi = CreateFFmpegStartInfo(ffmpeg, arguments);

        using var process = new Process { StartInfo = psi };
        var errorLines = new List<string>();
        process.ErrorDataReceived += (_, e) =>
        {
            if (!string.IsNullOrWhiteSpace(e.Data))
            {
                lock (errorLines) errorLines.Add(e.Data);
            }
        };

        process.Start();
        onProcessStarted?.Invoke(process);
        process.BeginErrorReadLine();
        var stdoutTask = process.StandardOutput.ReadToEndAsync(ct);

        using var registration = ct.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(true); } catch { }
        });

        await stdoutTask;
        await process.WaitForExitAsync(ct);

        if (process.ExitCode != 0)
        {
            if (File.Exists(outputPath))
            {
                try { File.Delete(outputPath); } catch { }
            }

            string errorSummary = ExtractErrorSummary(errorLines, process.ExitCode, HardwareVendor.CPU);
            throw new InvalidOperationException(errorSummary);
        }
    }

    private static string ExtractErrorSummary(List<string> errorLines, int exitCode, HardwareVendor vendor)
    {
        string? specificReason = null;
        lock (errorLines)
        {
            foreach (var line in errorLines)
            {
                if (line.Contains("amfrt64.dll failed to open", StringComparison.OrdinalIgnoreCase))
                {
                    specificReason = "AMD 驱动组件缺失 (amfrt64.dll 无法加载，系统未安装 AMD 驱动或处于远程桌面环境)";
                    break;
                }
                if (line.Contains("Failed to create  hardware device context", StringComparison.OrdinalIgnoreCase) ||
                    line.Contains("Failed to create hardware device context", StringComparison.OrdinalIgnoreCase))
                {
                    specificReason = $"显卡硬件上下文创建失败，当前显卡或驱动不支持 {vendor} 硬件加速";
                    break;
                }
                if (line.Contains("Error while opening encoder", StringComparison.OrdinalIgnoreCase))
                {
                    specificReason = "硬件编码器打开失败，显卡不支持当前编码格式或分辨率参数";
                    break;
                }
                if (line.Contains("nvencodeapi", StringComparison.OrdinalIgnoreCase) || line.Contains("libnvidia-encode", StringComparison.OrdinalIgnoreCase))
                {
                    specificReason = "NVIDIA NVENC 驱动组件未就绪或显卡不支持";
                    break;
                }
                if (line.Contains("Cannot open library", StringComparison.OrdinalIgnoreCase) || line.Contains("qsv", StringComparison.OrdinalIgnoreCase))
                {
                    specificReason = "Intel QSV 驱动未就绪或显卡不支持";
                    break;
                }
                if (line.Contains("Too many packets buffered", StringComparison.OrdinalIgnoreCase))
                {
                    specificReason = "复用队列溢出 (音视频同步缓冲超限，已通过扩大队列解决)";
                    break;
                }
            }

            if (specificReason == null)
            {
                for (int i = errorLines.Count - 1; i >= 0; i--)
                {
                    string l = errorLines[i].Trim();
                    if (!string.IsNullOrEmpty(l) &&
                        !l.StartsWith("frame=", StringComparison.OrdinalIgnoreCase) &&
                        !l.StartsWith("Conversion failed", StringComparison.OrdinalIgnoreCase) &&
                        !l.Contains("Terminating thread", StringComparison.OrdinalIgnoreCase) &&
                        !l.Contains("Task finished with error code", StringComparison.OrdinalIgnoreCase))
                    {
                        specificReason = l;
                        break;
                    }
                }
            }
        }

        if (exitCode == -1313558101 && specificReason == null)
        {
            specificReason = "AMD AMF 驱动报错 (硬件未知错误，通常由于显卡不支持10位HDR源色彩格式或驱动异常)";
        }

        string baseMsg = $"FFmpeg 转码失败 (代码: {exitCode})";
        return !string.IsNullOrEmpty(specificReason)
            ? $"{baseMsg}: {specificReason}"
            : baseMsg;
    }

    private static string BuildVideoCodecArguments(VideoCodecType codec, HardwareVendor vendor, int quality, string? deviceId = null)
    {
        if (OperatingSystem.IsLinux() && (vendor == HardwareVendor.AMD || vendor == HardwareVendor.Intel))
        {
            return codec == VideoCodecType.HEVC
                ? $"-c:v hevc_vaapi -qp {quality} -g 120"
                : $"-c:v h264_vaapi -qp {quality} -g 120";
        }

        string nvGpuArg = int.TryParse(deviceId, out int gpuIdx) ? $" -gpu {gpuIdx}" : string.Empty;

        return (codec, vendor) switch
        {
            (VideoCodecType.H264, HardwareVendor.Nvidia) => $"-c:v h264_nvenc{nvGpuArg} -preset p4 -cq {quality} -g 120",
            (VideoCodecType.HEVC, HardwareVendor.Nvidia) => $"-c:v hevc_nvenc{nvGpuArg} -preset p4 -cq {quality} -g 120",

            (VideoCodecType.H264, HardwareVendor.Intel) => $"-c:v h264_qsv -global_quality {quality} -preset fast -g 120",
            (VideoCodecType.HEVC, HardwareVendor.Intel) => $"-c:v hevc_qsv -global_quality {quality} -preset fast -g 120",

            (VideoCodecType.H264, HardwareVendor.AMD) => $"-c:v h264_amf -usage transcoding -quality speed -rc cqp -qp_i {quality} -qp_p {quality} -vbaq 0 -g 120",
            (VideoCodecType.HEVC, HardwareVendor.AMD) => $"-c:v hevc_amf -usage transcoding -quality speed -rc cqp -qp_i {quality} -qp_p {quality} -vbaq 0 -g 120",

            (VideoCodecType.H264, _) => $"-c:v libx264 -crf {quality} -preset faster -threads 0",
            (VideoCodecType.HEVC, _) => $"-c:v libx265 -crf {quality} -preset faster -threads 0",

            _ => $"-c:v libx264 -crf {quality} -preset faster -threads 0"
        };
    }
}
