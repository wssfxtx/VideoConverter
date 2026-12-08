using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using VideoConverter.Models;

namespace VideoConverter.Services;

public record TranscodeProgress(
    double Percentage,
    double Fps,
    string Speed,
    TimeSpan CurrentTime,
    TimeSpan TotalDuration,
    long OutputSizeBytes
);

public interface IFFmpegService
{
    string? CustomFFmpegPath { get; set; }
    string? FindFFmpeg();
    bool IsFFmpegAvailable();
    Task<string?> GetFFmpegVersionAsync(string? ffmpegPath = null, CancellationToken ct = default);
    Task<VideoFileInfo> ProbeVideoAsync(string filePath, CancellationToken ct = default);
    Task TranscodeAsync(
        string inputPath,
        string outputPath,
        ConversionProfile profile,
        VideoFileInfo sourceInfo,
        HardwareVendor activeVendor,
        IProgress<TranscodeProgress>? progress,
        Action<Process>? onProcessStarted,
        CancellationToken ct = default
    );

    Task MergeVideosAsync(
        IReadOnlyList<string> inputPaths,
        string outputPath,
        ConversionProfile profile,
        HardwareVendor activeVendor,
        IProgress<TranscodeProgress>? progress,
        Action<Process>? onProcessStarted,
        CancellationToken ct = default
    ) => throw new NotSupportedException("当前 FFmpeg 服务不支持视频合并。");
}
