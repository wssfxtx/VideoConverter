using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using VideoConverter.Models;

namespace VideoConverter.Services;

public interface ISambaService
{
    Task<SambaConnectionTestResult> TestConnectionAsync(SambaServerConfig server, CancellationToken ct = default);
    Task<SambaDirectoryListing> BrowseDirectoryAsync(SambaServerConfig server, string? shareName, string? relativePath, CancellationToken ct = default);
    Task<IReadOnlyList<SambaDirectoryEntry>> FindVideoFilesAsync(SambaServerConfig server, string shareName, IEnumerable<string> relativePaths, bool recursive = true, CancellationToken ct = default);
    Task<VideoFileInfo> ProbeRemoteMetaFallbackAsync(SambaServerConfig server, string shareName, string relativePath, CancellationToken ct = default);
    Task DownloadFileAsync(SambaServerConfig server, string shareName, string relativePath, string localDestPath, IProgress<double>? progress = null, CancellationToken ct = default);
    Task UploadFileAsync(SambaServerConfig server, string shareName, string relativePath, string localSourcePath, IProgress<double>? progress = null, CancellationToken ct = default);
    Task<bool> FileExistsAndNonEmptyAsync(SambaServerConfig server, string shareName, string relativePath, CancellationToken ct = default);
    Task DeleteFileAsync(SambaServerConfig server, string shareName, string relativePath, CancellationToken ct = default);
    Task<Stream> OpenReadStreamAsync(SambaServerConfig server, string shareName, string relativePath, CancellationToken ct = default);
}
