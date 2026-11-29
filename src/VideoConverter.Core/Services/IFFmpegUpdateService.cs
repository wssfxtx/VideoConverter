using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace VideoConverter.Services;

public record FFmpegUpdateCheckResult(
    bool HasUpdate,
    string? CurrentVersion,
    string? LatestVersion,
    string DownloadUrl,
    string PlatformRid = ""
);

public record FFmpegPlatformPackage(
    string PlatformRid,
    string ArchiveType,
    string DownloadUrl,
    string? FallbackDownloadUrl,
    string VersionCheckUrl,
    string ExecutableName,
    string ProbeExecutableName,
    bool IncludesSharedLibraries,
    IReadOnlyList<string> RequiredLibraryPrefixes
);

public interface IFFmpegUpdateService
{
    FFmpegPlatformPackage GetPlatformPackageInfo();
    Task<FFmpegUpdateCheckResult> CheckUpdateAsync(string? currentVersion, CancellationToken ct = default);
    Task<string> DownloadAndInstallFFmpegAsync(string installDir, IProgress<double>? progress = null, CancellationToken ct = default);
    Task<string> EnsureNativeLibrariesAsync(string ffmpegExePath, CancellationToken ct = default);
}
