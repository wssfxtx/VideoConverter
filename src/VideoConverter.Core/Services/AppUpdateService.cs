using System;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using VideoConverter.Models;

namespace VideoConverter.Services;

public sealed record AppUpdateInfo(
    string LatestVersion,
    string ReleaseUrl,
    string? DownloadUrl,
    string? AssetName);

public interface IAppUpdateService
{
    string CurrentVersion { get; }
    Task<AppUpdateInfo?> CheckAsync(AppUpdatePlatform platform, CancellationToken ct = default);
}

public sealed class AppUpdateService : IAppUpdateService
{
    private const string ReleasesApiUrl = "https://api.github.com/repos/wssfxtx/VideoConverter/releases/latest";
    private const string ReleasesPageUrl = "https://github.com/wssfxtx/VideoConverter/releases/latest";
    private static readonly TimeSpan CacheTtl = TimeSpan.FromHours(6);

    private static AppUpdateInfo? _cachedInfo;
    private static AppUpdatePlatform _cachedPlatform;
    private static DateTime _cacheTime = DateTime.MinValue;

    private readonly HttpClient _httpClient;

    public AppUpdateService(HttpClient? httpClient = null)
    {
        _httpClient = httpClient ?? new HttpClient();
        try
        {
            _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd($"ApexVideoConverter/{CurrentVersion}");
            _httpClient.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        }
        catch
        {
            // A malformed version string must never prevent the app from starting.
        }
    }

    public string CurrentVersion { get; } = GetCurrentVersion();

    private static string GetCurrentVersion()
    {
        var version = typeof(AppUpdateService).Assembly.GetName().Version;
        return version is null ? "0.0.0" : $"{version.Major}.{version.Minor}.{version.Build}";
    }

    public async Task<AppUpdateInfo?> CheckAsync(AppUpdatePlatform platform, CancellationToken ct = default)
    {
        if (_cachedInfo != null
            && _cachedPlatform == platform
            && DateTime.UtcNow - _cacheTime < CacheTtl)
        {
            return _cachedInfo;
        }

        try
        {
            using var response = await _httpClient.GetAsync(ReleasesApiUrl, ct);
            if (!response.IsSuccessStatusCode) return null;

            string json = await response.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            string tag = root.TryGetProperty("tag_name", out var tagElement)
                ? tagElement.GetString() ?? string.Empty
                : string.Empty;
            string latestVersion = tag.TrimStart('v', 'V');
            if (!IsNewer(latestVersion, CurrentVersion)) return null;

            string releaseUrl = root.TryGetProperty("html_url", out var htmlElement)
                ? htmlElement.GetString() ?? ReleasesPageUrl
                : ReleasesPageUrl;

            string? downloadUrl = null;
            string? assetName = null;
            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assets.EnumerateArray())
                {
                    string name = asset.TryGetProperty("name", out var nameElement)
                        ? nameElement.GetString() ?? string.Empty
                        : string.Empty;
                    if (!MatchesPlatform(name, platform)) continue;

                    downloadUrl = asset.TryGetProperty("browser_download_url", out var urlElement)
                        ? urlElement.GetString()
                        : null;
                    assetName = name;
                    break;
                }
            }

            var info = new AppUpdateInfo(latestVersion, releaseUrl, downloadUrl, assetName);
            _cachedInfo = info;
            _cachedPlatform = platform;
            _cacheTime = DateTime.UtcNow;
            return info;
        }
        catch
        {
            return null;
        }
    }

    private static bool MatchesPlatform(string name, AppUpdatePlatform platform)
    {
        string lower = name.ToLowerInvariant();
        return platform switch
        {
            AppUpdatePlatform.Android => lower.EndsWith(".apk"),
            AppUpdatePlatform.Windows => lower.Contains("win") && lower.EndsWith(".zip"),
            AppUpdatePlatform.Linux => lower.Contains("linux") && (lower.EndsWith(".tar.gz") || lower.EndsWith(".tgz")),
            AppUpdatePlatform.MacOS => (lower.Contains("osx") || lower.Contains("mac"))
                                       && (lower.EndsWith(".zip") || lower.EndsWith(".dmg") || lower.EndsWith(".tar.gz")),
            _ => false
        };
    }

    private static bool IsNewer(string latest, string current)
        => Version.TryParse(latest, out var left)
           && Version.TryParse(current, out var right)
           && left > right;
}
