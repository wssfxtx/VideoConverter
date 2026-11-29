using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Compressors.Xz;

namespace VideoConverter.Services;

public class FFmpegUpdateService : IFFmpegUpdateService
{
    private const string WinVersionCheckUrl = "https://www.gyan.dev/ffmpeg/builds/release-version";
    private const string WinReleaseZipUrl = "https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip";
    private const string WinBtbNSharedZipUrl = "https://github.com/BtbN/FFmpeg-Builds/releases/download/latest/ffmpeg-master-latest-win64-gpl-shared.zip";
    private const string WinArm64ZipUrl = "https://github.com/BtbN/FFmpeg-Builds/releases/download/latest/ffmpeg-master-latest-winarm64-gpl.zip";

    private const string LinuxX64SharedTarXzUrl = "https://github.com/BtbN/FFmpeg-Builds/releases/download/latest/ffmpeg-master-latest-linux64-gpl-shared.tar.xz";
    private const string LinuxX64StaticTarXzUrl = "https://github.com/BtbN/FFmpeg-Builds/releases/download/latest/ffmpeg-master-latest-linux64-gpl.tar.xz";
    private const string LinuxArm64SharedTarXzUrl = "https://github.com/BtbN/FFmpeg-Builds/releases/download/latest/ffmpeg-master-latest-linuxarm64-gpl-shared.tar.xz";
    private const string LinuxArm64StaticTarXzUrl = "https://github.com/BtbN/FFmpeg-Builds/releases/download/latest/ffmpeg-master-latest-linuxarm64-gpl.tar.xz";

    private const string OsxX64ZipUrl = "https://evermeet.cx/ffmpeg/getrelease/zip";

    private static readonly HttpClient HttpClient = new HttpClient
    {
        Timeout = TimeSpan.FromMinutes(10)
    };

    static FFmpegUpdateService()
    {
        HttpClient.DefaultRequestHeaders.UserAgent.ParseAdd("VideoConverter/1.0");
    }

    public FFmpegPlatformPackage GetPlatformPackageInfo()
    {
        var arch = RuntimeInformation.OSArchitecture;

        if (OperatingSystem.IsWindows())
        {
            if (arch == Architecture.Arm64)
            {
                return new FFmpegPlatformPackage(
                    PlatformRid: "win-arm64",
                    ArchiveType: "zip",
                    DownloadUrl: WinArm64ZipUrl,
                    FallbackDownloadUrl: WinReleaseZipUrl,
                    VersionCheckUrl: WinVersionCheckUrl,
                    ExecutableName: "ffmpeg.exe",
                    ProbeExecutableName: "ffprobe.exe",
                    IncludesSharedLibraries: false,
                    RequiredLibraryPrefixes: new[] { "avcodec", "avformat", "avutil", "swscale", "swresample" }
                );
            }

            return new FFmpegPlatformPackage(
                PlatformRid: "win-x64",
                ArchiveType: "zip",
                DownloadUrl: WinReleaseZipUrl,
                FallbackDownloadUrl: WinBtbNSharedZipUrl,
                VersionCheckUrl: WinVersionCheckUrl,
                ExecutableName: "ffmpeg.exe",
                ProbeExecutableName: "ffprobe.exe",
                IncludesSharedLibraries: false,
                RequiredLibraryPrefixes: new[] { "avcodec", "avformat", "avutil", "swscale", "swresample" }
            );
        }

        if (OperatingSystem.IsLinux())
        {
            if (arch == Architecture.Arm64)
            {
                return new FFmpegPlatformPackage(
                    PlatformRid: "linux-arm64",
                    ArchiveType: "tar.xz",
                    DownloadUrl: LinuxArm64SharedTarXzUrl,
                    FallbackDownloadUrl: LinuxArm64StaticTarXzUrl,
                    VersionCheckUrl: string.Empty,
                    ExecutableName: "ffmpeg",
                    ProbeExecutableName: "ffprobe",
                    IncludesSharedLibraries: true,
                    RequiredLibraryPrefixes: new[] { "libavcodec", "libavformat", "libavutil", "libswscale", "libswresample", "libavfilter" }
                );
            }

            return new FFmpegPlatformPackage(
                PlatformRid: "linux-x64",
                ArchiveType: "tar.xz",
                DownloadUrl: LinuxX64SharedTarXzUrl,
                FallbackDownloadUrl: LinuxX64StaticTarXzUrl,
                VersionCheckUrl: string.Empty,
                ExecutableName: "ffmpeg",
                ProbeExecutableName: "ffprobe",
                IncludesSharedLibraries: true,
                RequiredLibraryPrefixes: new[] { "libavcodec", "libavformat", "libavutil", "libswscale", "libswresample", "libavfilter" }
            );
        }

        return new FFmpegPlatformPackage(
            PlatformRid: arch == Architecture.Arm64 ? "osx-arm64" : "osx-x64",
            ArchiveType: "zip",
            DownloadUrl: OsxX64ZipUrl,
            FallbackDownloadUrl: null,
            VersionCheckUrl: string.Empty,
            ExecutableName: "ffmpeg",
            ProbeExecutableName: "ffprobe",
            IncludesSharedLibraries: false,
            RequiredLibraryPrefixes: Array.Empty<string>()
        );
    }

    public async Task<FFmpegUpdateCheckResult> CheckUpdateAsync(string? currentVersion, CancellationToken ct = default)
    {
        var pkg = GetPlatformPackageInfo();
        if (string.IsNullOrWhiteSpace(pkg.VersionCheckUrl))
        {
            return new FFmpegUpdateCheckResult(false, currentVersion, null, pkg.DownloadUrl, pkg.PlatformRid);
        }

        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(5));

            string latestVersionRaw = await HttpClient.GetStringAsync(pkg.VersionCheckUrl, cts.Token);
            string latestVersion = latestVersionRaw.Trim();

            if (string.IsNullOrWhiteSpace(latestVersion))
            {
                return new FFmpegUpdateCheckResult(false, currentVersion, null, pkg.DownloadUrl, pkg.PlatformRid);
            }

            if (string.IsNullOrWhiteSpace(currentVersion))
            {
                return new FFmpegUpdateCheckResult(true, null, latestVersion, pkg.DownloadUrl, pkg.PlatformRid);
            }

            string normCurrent = NormalizeVersion(currentVersion);
            string normLatest = NormalizeVersion(latestVersion);

            bool isNewer = CompareVersions(normLatest, normCurrent) > 0;
            return new FFmpegUpdateCheckResult(isNewer, currentVersion, latestVersion, pkg.DownloadUrl, pkg.PlatformRid);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to check for FFmpeg update: {ex.Message}");
            return new FFmpegUpdateCheckResult(false, currentVersion, null, pkg.DownloadUrl, pkg.PlatformRid);
        }
    }

    public async Task<string> DownloadAndInstallFFmpegAsync(string installDir, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        var pkg = GetPlatformPackageInfo();
        Directory.CreateDirectory(installDir);

        try
        {
            return await DownloadAndExtractPackageAsync(pkg.DownloadUrl, pkg, installDir, progress, ct);
        }
        catch (Exception primaryEx) when (!string.IsNullOrWhiteSpace(pkg.FallbackDownloadUrl) && !ct.IsCancellationRequested)
        {
            Debug.WriteLine($"Primary FFmpeg download failed ({primaryEx.Message}), trying fallback {pkg.FallbackDownloadUrl}");
            return await DownloadAndExtractPackageAsync(pkg.FallbackDownloadUrl!, pkg, installDir, progress, ct);
        }
    }

    private async Task<string> DownloadAndExtractPackageAsync(
        string url,
        FFmpegPlatformPackage pkg,
        string installDir,
        IProgress<double>? progress,
        CancellationToken ct)
    {
        string ext = url.EndsWith(".tar.xz", StringComparison.OrdinalIgnoreCase) ? ".tar.xz" : ".zip";
        string tempArchive = Path.Combine(Path.GetTempPath(), $"ffmpeg_{pkg.PlatformRid}_{Guid.NewGuid():N}{ext}");

        try
        {
            using (var response = await HttpClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                response.EnsureSuccessStatusCode();

                long? totalBytes = response.Content.Headers.ContentLength;
                await using var contentStream = await response.Content.ReadAsStreamAsync(ct);
                await using var fileStream = new FileStream(tempArchive, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);

                var buffer = new byte[81920];
                long totalRead = 0;
                int bytesRead;

                while ((bytesRead = await contentStream.ReadAsync(buffer, 0, buffer.Length, ct)) > 0)
                {
                    await fileStream.WriteAsync(buffer.AsMemory(0, bytesRead), ct);
                    totalRead += bytesRead;

                    if (totalBytes.HasValue && totalBytes.Value > 0)
                    {
                        double pct = (double)totalRead / totalBytes.Value * 90.0;
                        progress?.Report(Math.Clamp(pct, 0, 90.0));
                    }
                }
            }

            progress?.Report(92.0);

            if (ext == ".zip")
            {
                await ExtractZipPackageAsync(tempArchive, installDir, pkg, ct);
            }
            else
            {
                await ExtractTarXzPackageAsync(tempArchive, installDir, pkg, ct);
            }

            progress?.Report(97.0);

            string installedExe = Path.Combine(installDir, pkg.ExecutableName);
            if (!File.Exists(installedExe))
            {
                throw new FileNotFoundException($"解压完成但未在安装包中定位到 {pkg.ExecutableName}");
            }

            // Verify native libraries; on Linux if shared build misses host .so deps, fallback to static build
            string verifiedExe = await EnsureNativeLibrariesAsync(installedExe, ct);
            progress?.Report(100.0);
            return verifiedExe;
        }
        finally
        {
            try
            {
                if (File.Exists(tempArchive)) File.Delete(tempArchive);
            }
            catch { }
        }
    }

    private static Task ExtractZipPackageAsync(string zipPath, string installDir, FFmpegPlatformPackage pkg, CancellationToken ct)
    {
        return Task.Run(() =>
        {
            string libDir = Path.Combine(installDir, "lib");
            using var archive = ZipFile.OpenRead(zipPath);

            foreach (var entry in archive.Entries)
            {
                ct.ThrowIfCancellationRequested();
                if (string.IsNullOrEmpty(entry.Name)) continue;

                string fileName = entry.Name;
                if (fileName.Equals(pkg.ExecutableName, StringComparison.OrdinalIgnoreCase) ||
                    fileName.Equals(pkg.ProbeExecutableName, StringComparison.OrdinalIgnoreCase))
                {
                    string destinationPath = Path.Combine(installDir, fileName);
                    entry.ExtractToFile(destinationPath, overwrite: true);
                    EnsureUnixExecutable(destinationPath);
                }
                else if (fileName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                {
                    // Extract Windows shared FFmpeg DLLs side-by-side with ffmpeg.exe
                    string destinationPath = Path.Combine(installDir, fileName);
                    entry.ExtractToFile(destinationPath, overwrite: true);
                }
                else if (fileName.Contains(".so", StringComparison.OrdinalIgnoreCase) ||
                         fileName.EndsWith(".dylib", StringComparison.OrdinalIgnoreCase))
                {
                    Directory.CreateDirectory(libDir);
                    string destinationPath = Path.Combine(libDir, fileName);
                    entry.ExtractToFile(destinationPath, overwrite: true);
                    EnsureUnixExecutable(destinationPath);
                }
            }
        }, ct);
    }

    private static async Task ExtractTarXzPackageAsync(string tarXzPath, string installDir, FFmpegPlatformPackage pkg, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows() && await TryExtractTarXzWithSystemTarAsync(tarXzPath, installDir, pkg, ct))
        {
            return;
        }

        await Task.Run(() =>
        {
            string libDir = Path.Combine(installDir, "lib");
            var deferredSymlinks = new List<(string LinkPath, string TargetName)>();

            using var fileStream = File.OpenRead(tarXzPath);
            using var xzStream = new XZStream(fileStream);
            using var tarReader = new TarReader(xzStream);

            TarEntry? entry;
            while ((entry = tarReader.GetNextEntry()) != null)
            {
                ct.ThrowIfCancellationRequested();

                if (entry.EntryType == TarEntryType.Directory) continue;

                string entryName = Path.GetFileName(entry.Name.TrimEnd('/'));
                if (string.IsNullOrEmpty(entryName)) continue;

                bool isBinary = entryName.Equals(pkg.ExecutableName, StringComparison.Ordinal) ||
                                entryName.Equals(pkg.ProbeExecutableName, StringComparison.Ordinal);
                bool isSharedLib = entry.Name.Contains("/lib/", StringComparison.Ordinal) &&
                                   (entryName.EndsWith(".so", StringComparison.Ordinal) ||
                                    entryName.Contains(".so.", StringComparison.Ordinal));

                if (!isBinary && !isSharedLib) continue;

                string destDir = isBinary ? installDir : libDir;
                Directory.CreateDirectory(destDir);
                string destPath = Path.Combine(destDir, entryName);

                if (entry.EntryType == TarEntryType.SymbolicLink || entry.EntryType == TarEntryType.HardLink)
                {
                    deferredSymlinks.Add((destPath, Path.GetFileName(entry.LinkName)));
                    continue;
                }

                if (entry.DataStream != null)
                {
                    using var outStream = File.Create(destPath);
                    entry.DataStream.CopyTo(outStream);
                    EnsureUnixExecutable(destPath);
                }
            }

            foreach (var (linkPath, targetName) in deferredSymlinks)
            {
                if (string.IsNullOrEmpty(targetName)) continue;
                try
                {
                    if (File.Exists(linkPath)) File.Delete(linkPath);

                    if (!OperatingSystem.IsWindows())
                    {
                        File.CreateSymbolicLink(linkPath, targetName);
                    }
                    else
                    {
                        string targetFull = Path.Combine(Path.GetDirectoryName(linkPath)!, targetName);
                        if (File.Exists(targetFull)) File.Copy(targetFull, linkPath, true);
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Failed creating library symlink {linkPath} -> {targetName}: {ex.Message}");
                }
            }
        }, ct);
    }

    private static async Task<bool> TryExtractTarXzWithSystemTarAsync(
        string tarXzPath,
        string installDir,
        FFmpegPlatformPackage pkg,
        CancellationToken ct)
    {
        string tempExtract = Path.Combine(Path.GetTempPath(), $"ffmpeg_extract_{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(tempExtract);
            var psi = new ProcessStartInfo
            {
                FileName = "tar",
                Arguments = $"-xJf \"{tarXzPath}\" -C \"{tempExtract}\"",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using var proc = Process.Start(psi);
            if (proc == null) return false;
            await proc.WaitForExitAsync(ct);
            if (proc.ExitCode != 0) return false;

            foreach (var binFile in Directory.EnumerateFiles(tempExtract, "*", SearchOption.AllDirectories))
            {
                string name = Path.GetFileName(binFile);
                if (name.Equals(pkg.ExecutableName, StringComparison.Ordinal) ||
                    name.Equals(pkg.ProbeExecutableName, StringComparison.Ordinal))
                {
                    string dest = Path.Combine(installDir, name);
                    File.Copy(binFile, dest, overwrite: true);
                    EnsureUnixExecutable(dest);
                }
            }

            string libDestDir = Path.Combine(installDir, "lib");
            foreach (var libDirFound in Directory.EnumerateDirectories(tempExtract, "lib", SearchOption.AllDirectories))
            {
                Directory.CreateDirectory(libDestDir);
                foreach (var entryPath in Directory.EnumerateFileSystemEntries(libDirFound))
                {
                    string name = Path.GetFileName(entryPath);
                    if (!name.EndsWith(".so", StringComparison.Ordinal) && !name.Contains(".so.", StringComparison.Ordinal))
                        continue;

                    string dest = Path.Combine(libDestDir, name);
                    if (File.Exists(dest)) File.Delete(dest);

                    var info = new FileInfo(entryPath);
                    if (!string.IsNullOrEmpty(info.LinkTarget))
                    {
                        File.CreateSymbolicLink(dest, Path.GetFileName(info.LinkTarget));
                    }
                    else if (File.Exists(entryPath))
                    {
                        File.Copy(entryPath, dest, overwrite: true);
                        EnsureUnixExecutable(dest);
                    }
                }
            }

            return File.Exists(Path.Combine(installDir, pkg.ExecutableName));
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"System tar extraction failed, falling back to managed: {ex.Message}");
            return false;
        }
        finally
        {
            try { if (Directory.Exists(tempExtract)) Directory.Delete(tempExtract, recursive: true); } catch { }
        }
    }

    public async Task<string> EnsureNativeLibrariesAsync(string ffmpegExePath, CancellationToken ct = default)
    {
        if (!File.Exists(ffmpegExePath)) return ffmpegExePath;
        EnsureUnixExecutable(ffmpegExePath);

        string installDir = Path.GetDirectoryName(ffmpegExePath) ?? AppContext.BaseDirectory;
        string probePath = Path.Combine(installDir, OperatingSystem.IsWindows() ? "ffprobe.exe" : "ffprobe");
        if (File.Exists(probePath)) EnsureUnixExecutable(probePath);

        if (!OperatingSystem.IsLinux())
        {
            return ffmpegExePath;
        }

        // On Linux, test running `ffmpeg -version` with local lib/ in LD_LIBRARY_PATH
        if (await CanExecuteFFmpegAsync(ffmpegExePath, installDir, ct))
        {
            return ffmpegExePath;
        }

        // If shared libs are incompatible with host distro libc/deps, fallback to static build
        var pkg = GetPlatformPackageInfo();
        if (!string.IsNullOrWhiteSpace(pkg.FallbackDownloadUrl) && pkg.IncludesSharedLibraries)
        {
            Debug.WriteLine("Shared FFmpeg build missing system libraries on Linux, falling back to static GPL build...");
            var staticPkg = pkg with { IncludesSharedLibraries = false, FallbackDownloadUrl = null };
            return await DownloadAndExtractPackageAsync(pkg.FallbackDownloadUrl!, staticPkg, installDir, null, ct);
        }

        return ffmpegExePath;
    }

    private static async Task<bool> CanExecuteFFmpegAsync(string ffmpegPath, string installDir, CancellationToken ct)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = ffmpegPath,
                Arguments = "-version",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            string libDir = Path.Combine(installDir, "lib");
            if (Directory.Exists(libDir))
            {
                string existingLd = Environment.GetEnvironmentVariable("LD_LIBRARY_PATH") ?? string.Empty;
                psi.Environment["LD_LIBRARY_PATH"] = string.IsNullOrEmpty(existingLd) ? libDir : $"{libDir}:{existingLd}";
            }

            using var process = Process.Start(psi);
            if (process == null) return false;
            await process.WaitForExitAsync(ct);
            return process.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    private static void EnsureUnixExecutable(string path)
    {
        if (OperatingSystem.IsWindows() || !File.Exists(path)) return;
        try
        {
            File.SetUnixFileMode(
                path,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        }
        catch { }
    }

    private static string NormalizeVersion(string v)
    {
        v = v.Trim().TrimStart('v', 'V');
        var match = Regex.Match(v, @"^(\d+(\.\d+)*)");
        return match.Success ? match.Groups[1].Value : v;
    }

    private static int CompareVersions(string v1, string v2)
    {
        if (Version.TryParse(v1, out var ver1) && Version.TryParse(v2, out var ver2))
        {
            return ver1.CompareTo(ver2);
        }
        return string.Compare(v1, v2, StringComparison.OrdinalIgnoreCase);
    }
}
