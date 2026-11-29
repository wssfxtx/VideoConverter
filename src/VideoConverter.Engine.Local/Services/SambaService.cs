using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using SMBLibrary;
using SMBLibrary.Client;
using VideoConverter.Models;
using FileAttributes = SMBLibrary.FileAttributes;

namespace VideoConverter.Services;

public class SambaService : ISambaService
{
    private readonly IFileDiscoveryService _fileDiscoveryService;

    public SambaService(IFileDiscoveryService fileDiscoveryService)
    {
        _fileDiscoveryService = fileDiscoveryService;
    }

    public static string BuildSambaUri(string serverId, string shareName, string relativePath)
    {
        string normRel = NormalizeSmbPath(relativePath).Replace('\\', '/');
        return string.IsNullOrEmpty(normRel)
            ? $"smb://{serverId}/{shareName}"
            : $"smb://{serverId}/{shareName}/{normRel}";
    }

    public static bool TryParseSambaUri(string uri, out string serverId, out string shareName, out string relativePath)
    {
        serverId = string.Empty;
        shareName = string.Empty;
        relativePath = string.Empty;

        if (string.IsNullOrWhiteSpace(uri) || !uri.StartsWith("smb://", StringComparison.OrdinalIgnoreCase))
            return false;

        string rest = uri.Substring("smb://".Length).TrimStart('/');
        int firstSlash = rest.IndexOf('/');
        if (firstSlash <= 0) return false;

        serverId = rest.Substring(0, firstSlash);
        string afterServer = rest.Substring(firstSlash + 1);
        int secondSlash = afterServer.IndexOf('/');
        if (secondSlash < 0)
        {
            shareName = afterServer;
            relativePath = string.Empty;
        }
        else
        {
            shareName = afterServer.Substring(0, secondSlash);
            relativePath = afterServer.Substring(secondSlash + 1);
        }

        return !string.IsNullOrWhiteSpace(serverId) && !string.IsNullOrWhiteSpace(shareName);
    }

    private static string NormalizeSmbPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return string.Empty;
        return path.Replace('/', '\\').Trim('\\');
    }

    private static SMB2Client ConnectAndLogin(SambaServerConfig server)
    {
        if (string.IsNullOrWhiteSpace(server.Host))
        {
            throw new ArgumentException("Samba 服务器地址不能为空。");
        }

        var client = new SMB2Client();
        bool connected = IPAddress.TryParse(server.Host.Trim(), out var ip)
            ? client.Connect(ip, SMBTransportType.DirectTCPTransport)
            : client.Connect(server.Host.Trim(), SMBTransportType.DirectTCPTransport);

        if (!connected)
        {
            throw new IOException($"无法连接到 Samba 服务器 {server.Host}:{server.Port}");
        }

        NTStatus loginStatus = client.Login(
            server.Domain ?? string.Empty,
            server.Username ?? string.Empty,
            server.Password ?? string.Empty);

        if (loginStatus != NTStatus.STATUS_SUCCESS)
        {
            client.Disconnect();
            throw new UnauthorizedAccessException($"Samba 登录失败 ({loginStatus})，请检查用户名、密码或域配置。");
        }

        return client;
    }

    public Task<SambaConnectionTestResult> TestConnectionAsync(SambaServerConfig server, CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            SMB2Client? client = null;
            try
            {
                client = ConnectAndLogin(server);
                var shares = client.ListShares(out NTStatus listStatus);
                var visibleShares = listStatus == NTStatus.STATUS_SUCCESS
                    ? shares.Where(s => !s.EndsWith("$", StringComparison.Ordinal)).ToList()
                    : new List<string>();

                if (!string.IsNullOrWhiteSpace(server.ShareName))
                {
                    var store = client.TreeConnect(server.ShareName.Trim(), out NTStatus treeStatus);
                    if (treeStatus != NTStatus.STATUS_SUCCESS || store == null)
                    {
                        return new SambaConnectionTestResult
                        {
                            Success = false,
                            Message = $"已登录主机，但无法挂载共享目录 '{server.ShareName}' ({treeStatus})",
                            Shares = visibleShares
                        };
                    }
                    store.Disconnect();
                }

                return new SambaConnectionTestResult
                {
                    Success = true,
                    Message = visibleShares.Count > 0
                        ? $"连接成功，发现 {visibleShares.Count} 个可用共享目录"
                        : "连接成功",
                    Shares = visibleShares
                };
            }
            catch (Exception ex)
            {
                return new SambaConnectionTestResult
                {
                    Success = false,
                    Message = ex.Message
                };
            }
            finally
            {
                if (client != null)
                {
                    try { client.Logoff(); } catch { }
                    try { client.Disconnect(); } catch { }
                }
            }
        }, ct);
    }

    public Task<SambaDirectoryListing> BrowseDirectoryAsync(
        SambaServerConfig server,
        string? shareName,
        string? relativePath,
        CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            SMB2Client? client = null;
            try
            {
                client = ConnectAndLogin(server);

                string activeShare = string.IsNullOrWhiteSpace(shareName)
                    ? server.ShareName?.Trim() ?? string.Empty
                    : shareName.Trim();

                // If no share selected, list available SMB shares on this server
                if (string.IsNullOrWhiteSpace(activeShare))
                {
                    var shares = client.ListShares(out NTStatus listStatus);
                    if (listStatus != NTStatus.STATUS_SUCCESS)
                    {
                        throw new IOException($"获取共享列表失败: {listStatus}");
                    }

                    var shareEntries = shares
                        .Where(s => !s.EndsWith("$", StringComparison.Ordinal))
                        .OrderBy(s => s, StringComparer.OrdinalIgnoreCase)
                        .Select(s => new SambaDirectoryEntry
                        {
                            Name = s,
                            ShareName = s,
                            RelativePath = string.Empty,
                            FullSambaUri = BuildSambaUri(server.Id, s, string.Empty),
                            IsShare = true,
                            IsDirectory = true
                        })
                        .ToList();

                    return new SambaDirectoryListing
                    {
                        ServerId = server.Id,
                        ServerName = server.Name,
                        ShareName = string.Empty,
                        CurrentPath = string.Empty,
                        Entries = shareEntries
                    };
                }

                var store = client.TreeConnect(activeShare, out NTStatus treeStatus);
                if (treeStatus != NTStatus.STATUS_SUCCESS || store == null)
                {
                    throw new IOException($"无法打开共享目录 '{activeShare}': {treeStatus}");
                }

                try
                {
                    string normPath = NormalizeSmbPath(relativePath ?? server.BasePath);
                    var items = QueryDirectoryItems(store, normPath);

                    var entries = new List<SambaDirectoryEntry>();
                    foreach (var item in items)
                    {
                        if (item.FileName == "." || item.FileName == "..") continue;
                        bool isDir = (item.FileAttributes & FileAttributes.Directory) != 0;
                        string childRel = string.IsNullOrEmpty(normPath) ? item.FileName : $"{normPath}\\{item.FileName}";

                        if (isDir)
                        {
                            entries.Add(new SambaDirectoryEntry
                            {
                                Name = item.FileName,
                                ShareName = activeShare,
                                RelativePath = childRel.Replace('\\', '/'),
                                FullSambaUri = BuildSambaUri(server.Id, activeShare, childRel),
                                IsDirectory = true
                            });
                        }
                        else if (_fileDiscoveryService.IsSupportedVideoFile(item.FileName))
                        {
                            entries.Add(new SambaDirectoryEntry
                            {
                                Name = item.FileName,
                                ShareName = activeShare,
                                RelativePath = childRel.Replace('\\', '/'),
                                FullSambaUri = BuildSambaUri(server.Id, activeShare, childRel),
                                IsVideo = true,
                                SizeBytes = item.EndOfFile
                            });
                        }
                    }

                    entries = entries
                        .OrderByDescending(e => e.IsDirectory)
                        .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
                        .ToList();

                    string? parentShare = null;
                    string? parentPath = null;
                    if (!string.IsNullOrEmpty(normPath))
                    {
                        int lastSep = normPath.LastIndexOf('\\');
                        parentShare = activeShare;
                        parentPath = lastSep > 0 ? normPath.Substring(0, lastSep).Replace('\\', '/') : string.Empty;
                    }
                    else if (string.IsNullOrWhiteSpace(server.ShareName))
                    {
                        parentShare = string.Empty;
                        parentPath = string.Empty;
                    }

                    return new SambaDirectoryListing
                    {
                        ServerId = server.Id,
                        ServerName = server.Name,
                        ShareName = activeShare,
                        CurrentPath = normPath.Replace('\\', '/'),
                        ParentShareName = parentShare,
                        ParentPath = parentPath,
                        Entries = entries
                    };
                }
                finally
                {
                    store.Disconnect();
                }
            }
            finally
            {
                if (client != null)
                {
                    try { client.Logoff(); } catch { }
                    try { client.Disconnect(); } catch { }
                }
            }
        }, ct);
    }

    public Task<IReadOnlyList<SambaDirectoryEntry>> FindVideoFilesAsync(
        SambaServerConfig server,
        string shareName,
        IEnumerable<string> relativePaths,
        bool recursive = true,
        CancellationToken ct = default)
    {
        return Task.Run<IReadOnlyList<SambaDirectoryEntry>>(() =>
        {
            var results = new List<SambaDirectoryEntry>();
            SMB2Client? client = null;
            try
            {
                client = ConnectAndLogin(server);
                var store = client.TreeConnect(shareName, out NTStatus treeStatus);
                if (treeStatus != NTStatus.STATUS_SUCCESS || store == null)
                {
                    throw new IOException($"无法挂载共享目录 '{shareName}': {treeStatus}");
                }

                try
                {
                    foreach (var rawPath in relativePaths)
                    {
                        ct.ThrowIfCancellationRequested();
                        string norm = NormalizeSmbPath(rawPath);

                        if (string.IsNullOrEmpty(norm))
                        {
                            CollectDirectoryVideos(store, server.Id, shareName, string.Empty, recursive, results, ct);
                            continue;
                        }

                        // Check whether path is file or directory
                        NTStatus openStatus = store.CreateFile(
                            out object handle,
                            out _,
                            norm,
                            AccessMask.GENERIC_READ,
                            0,
                            ShareAccess.Read | ShareAccess.Write,
                            CreateDisposition.FILE_OPEN,
                            0,
                            null);

                        if (openStatus != NTStatus.STATUS_SUCCESS) continue;

                        bool isDir = false;
                        long fileSize = 0;
                        try
                        {
                            if (store.GetFileInformation(out FileInformation info, handle, FileInformationClass.FileStandardInformation) == NTStatus.STATUS_SUCCESS &&
                                info is FileStandardInformation stdInfo)
                            {
                                isDir = stdInfo.Directory;
                                fileSize = stdInfo.EndOfFile;
                            }
                        }
                        finally
                        {
                            store.CloseFile(handle);
                        }

                        if (isDir)
                        {
                            CollectDirectoryVideos(store, server.Id, shareName, norm, recursive, results, ct);
                        }
                        else if (_fileDiscoveryService.IsSupportedVideoFile(norm))
                        {
                            results.Add(new SambaDirectoryEntry
                            {
                                Name = Path.GetFileName(norm.Replace('\\', '/')),
                                ShareName = shareName,
                                RelativePath = norm.Replace('\\', '/'),
                                FullSambaUri = BuildSambaUri(server.Id, shareName, norm),
                                IsVideo = true,
                                SizeBytes = fileSize
                            });
                        }
                    }
                }
                finally
                {
                    store.Disconnect();
                }
            }
            finally
            {
                if (client != null)
                {
                    try { client.Logoff(); } catch { }
                    try { client.Disconnect(); } catch { }
                }
            }

            return results;
        }, ct);
    }

    private void CollectDirectoryVideos(
        ISMBFileStore store,
        string serverId,
        string shareName,
        string smbDir,
        bool recursive,
        List<SambaDirectoryEntry> results,
        CancellationToken ct)
    {
        foreach (var item in QueryDirectoryItems(store, smbDir))
        {
            ct.ThrowIfCancellationRequested();
            if (item.FileName == "." || item.FileName == "..") continue;

            string child = string.IsNullOrEmpty(smbDir) ? item.FileName : $"{smbDir}\\{item.FileName}";
            bool isDir = (item.FileAttributes & FileAttributes.Directory) != 0;

            if (isDir)
            {
                if (recursive)
                {
                    CollectDirectoryVideos(store, serverId, shareName, child, recursive: true, results, ct);
                }
            }
            else if (_fileDiscoveryService.IsSupportedVideoFile(item.FileName))
            {
                results.Add(new SambaDirectoryEntry
                {
                    Name = item.FileName,
                    ShareName = shareName,
                    RelativePath = child.Replace('\\', '/'),
                    FullSambaUri = BuildSambaUri(serverId, shareName, child),
                    IsVideo = true,
                    SizeBytes = item.EndOfFile
                });
            }
        }
    }

    private static List<FileDirectoryInformation> QueryDirectoryItems(ISMBFileStore store, string smbDir)
    {
        NTStatus status = store.CreateFile(
            out object dirHandle,
            out _,
            smbDir,
            AccessMask.GENERIC_READ,
            FileAttributes.Directory,
            ShareAccess.Read | ShareAccess.Write,
            CreateDisposition.FILE_OPEN,
            CreateOptions.FILE_DIRECTORY_FILE,
            null);

        if (status != NTStatus.STATUS_SUCCESS)
        {
            throw new IOException($"无法读取 Samba 目录 '{smbDir}': {status}");
        }

        try
        {
            NTStatus qStatus = store.QueryDirectory(out List<QueryDirectoryFileInformation> rawList, dirHandle, "*", FileInformationClass.FileDirectoryInformation);
            if (qStatus != NTStatus.STATUS_SUCCESS && qStatus != NTStatus.STATUS_NO_MORE_FILES)
            {
                throw new IOException($"枚举 Samba 目录 '{smbDir}' 失败: {qStatus}");
            }

            return rawList.OfType<FileDirectoryInformation>().ToList();
        }
        finally
        {
            store.CloseFile(dirHandle);
        }
    }

    public Task<VideoFileInfo> ProbeRemoteMetaFallbackAsync(
        SambaServerConfig server,
        string shareName,
        string relativePath,
        CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            string norm = NormalizeSmbPath(relativePath);
            var info = new VideoFileInfo
            {
                FilePath = BuildSambaUri(server.Id, shareName, norm),
                FileName = Path.GetFileName(norm.Replace('\\', '/'))
            };

            SMB2Client? client = null;
            try
            {
                client = ConnectAndLogin(server);
                var store = client.TreeConnect(shareName, out NTStatus treeStatus);
                if (treeStatus == NTStatus.STATUS_SUCCESS && store != null)
                {
                    try
                    {
                        if (store.CreateFile(out object handle, out _, norm, AccessMask.GENERIC_READ, 0,
                            ShareAccess.Read | ShareAccess.Write, CreateDisposition.FILE_OPEN, 0, null) == NTStatus.STATUS_SUCCESS)
                        {
                            try
                            {
                                if (store.GetFileInformation(out FileInformation fileInfo, handle, FileInformationClass.FileStandardInformation) == NTStatus.STATUS_SUCCESS &&
                                    fileInfo is FileStandardInformation std)
                                {
                                    info.FileSizeBytes = std.EndOfFile;
                                }
                            }
                            finally
                            {
                                store.CloseFile(handle);
                            }
                        }
                    }
                    finally
                    {
                        store.Disconnect();
                    }
                }
            }
            catch { }
            finally
            {
                if (client != null)
                {
                    try { client.Logoff(); } catch { }
                    try { client.Disconnect(); } catch { }
                }
            }

            return info;
        }, ct);
    }

    public Task DownloadFileAsync(
        SambaServerConfig server,
        string shareName,
        string relativePath,
        string localDestPath,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            string norm = NormalizeSmbPath(relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(localDestPath)!);

            SMB2Client? client = null;
            try
            {
                client = ConnectAndLogin(server);
                var store = client.TreeConnect(shareName, out NTStatus treeStatus);
                if (treeStatus != NTStatus.STATUS_SUCCESS || store == null)
                {
                    throw new IOException($"无法挂载共享目录 '{shareName}': {treeStatus}");
                }

                try
                {
                    NTStatus openStatus = store.CreateFile(
                        out object handle,
                        out _,
                        norm,
                        AccessMask.GENERIC_READ | AccessMask.SYNCHRONIZE,
                        FileAttributes.Normal,
                        ShareAccess.Read,
                        CreateDisposition.FILE_OPEN,
                        CreateOptions.FILE_NON_DIRECTORY_FILE | CreateOptions.FILE_SYNCHRONOUS_IO_NONALERT,
                        null);

                    if (openStatus != NTStatus.STATUS_SUCCESS)
                    {
                        throw new IOException($"无法打开 Samba 文件 '{norm}': {openStatus}");
                    }

                    try
                    {
                        long totalSize = 0;
                        if (store.GetFileInformation(out FileInformation fi, handle, FileInformationClass.FileStandardInformation) == NTStatus.STATUS_SUCCESS &&
                            fi is FileStandardInformation std)
                        {
                            totalSize = std.EndOfFile;
                        }

                        int chunkSize = (int)Math.Min(client.MaxReadSize, 1024 * 1024);
                        if (chunkSize <= 0) chunkSize = 65536;

                        using var outStream = File.Create(localDestPath);
                        long offset = 0;
                        while (true)
                        {
                            ct.ThrowIfCancellationRequested();
                            NTStatus readStatus = store.ReadFile(out byte[] data, handle, offset, chunkSize);
                            if (readStatus == NTStatus.STATUS_END_OF_FILE || data == null || data.Length == 0)
                            {
                                break;
                            }
                            if (readStatus != NTStatus.STATUS_SUCCESS)
                            {
                                throw new IOException($"读取 Samba 文件 '{norm}' 失败: {readStatus}");
                            }

                            outStream.Write(data, 0, data.Length);
                            offset += data.Length;
                            if (totalSize > 0)
                            {
                                progress?.Report(Math.Clamp((double)offset / totalSize * 100.0, 0, 100.0));
                            }
                        }
                    }
                    finally
                    {
                        store.CloseFile(handle);
                    }
                }
                finally
                {
                    store.Disconnect();
                }
            }
            finally
            {
                if (client != null)
                {
                    try { client.Logoff(); } catch { }
                    try { client.Disconnect(); } catch { }
                }
            }
        }, ct);
    }

    public Task UploadFileAsync(
        SambaServerConfig server,
        string shareName,
        string relativePath,
        string localSourcePath,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            string norm = NormalizeSmbPath(relativePath);
            SMB2Client? client = null;
            try
            {
                client = ConnectAndLogin(server);
                var store = client.TreeConnect(shareName, out NTStatus treeStatus);
                if (treeStatus != NTStatus.STATUS_SUCCESS || store == null)
                {
                    throw new IOException($"无法挂载共享目录 '{shareName}': {treeStatus}");
                }

                try
                {
                    EnsureRemoteDirectoryExists(store, Path.GetDirectoryName(norm));

                    NTStatus createStatus = store.CreateFile(
                        out object handle,
                        out _,
                        norm,
                        AccessMask.GENERIC_WRITE | AccessMask.SYNCHRONIZE,
                        FileAttributes.Normal,
                        ShareAccess.None,
                        CreateDisposition.FILE_OVERWRITE_IF,
                        CreateOptions.FILE_NON_DIRECTORY_FILE | CreateOptions.FILE_SYNCHRONOUS_IO_NONALERT,
                        null);

                    if (createStatus != NTStatus.STATUS_SUCCESS)
                    {
                        throw new IOException($"无法在 Samba 创建输出文件 '{norm}': {createStatus}");
                    }

                    try
                    {
                        long totalSize = new FileInfo(localSourcePath).Length;
                        int chunkSize = (int)Math.Min(client.MaxWriteSize, 1024 * 1024);
                        if (chunkSize <= 0) chunkSize = 65536;

                        byte[] buffer = new byte[chunkSize];
                        using var inStream = File.OpenRead(localSourcePath);
                        long offset = 0;
                        int bytesRead;
                        while ((bytesRead = inStream.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            ct.ThrowIfCancellationRequested();
                            byte[] slice = bytesRead == buffer.Length ? buffer : buffer.Take(bytesRead).ToArray();
                            NTStatus writeStatus = store.WriteFile(out int written, handle, offset, slice);
                            if (writeStatus != NTStatus.STATUS_SUCCESS || written != bytesRead)
                            {
                                throw new IOException($"写入 Samba 文件 '{norm}' 失败: {writeStatus}");
                            }
                            offset += written;
                            if (totalSize > 0)
                            {
                                progress?.Report(Math.Clamp((double)offset / totalSize * 100.0, 0, 100.0));
                            }
                        }

                        store.FlushFileBuffers(handle);
                    }
                    finally
                    {
                        store.CloseFile(handle);
                    }
                }
                finally
                {
                    store.Disconnect();
                }
            }
            finally
            {
                if (client != null)
                {
                    try { client.Logoff(); } catch { }
                    try { client.Disconnect(); } catch { }
                }
            }
        }, ct);
    }

    private static void EnsureRemoteDirectoryExists(ISMBFileStore store, string? smbDir)
    {
        if (string.IsNullOrWhiteSpace(smbDir)) return;
        string[] parts = smbDir.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        string running = string.Empty;
        foreach (var part in parts)
        {
            running = string.IsNullOrEmpty(running) ? part : $"{running}\\{part}";
            if (store.CreateFile(
                out object handle,
                out _,
                running,
                AccessMask.GENERIC_READ,
                FileAttributes.Directory,
                ShareAccess.Read | ShareAccess.Write,
                CreateDisposition.FILE_OPEN_IF,
                CreateOptions.FILE_DIRECTORY_FILE,
                null) == NTStatus.STATUS_SUCCESS)
            {
                store.CloseFile(handle);
            }
        }
    }

    public Task<bool> FileExistsAndNonEmptyAsync(
        SambaServerConfig server,
        string shareName,
        string relativePath,
        CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            string norm = NormalizeSmbPath(relativePath);
            SMB2Client? client = null;
            try
            {
                client = ConnectAndLogin(server);
                var store = client.TreeConnect(shareName, out NTStatus treeStatus);
                if (treeStatus != NTStatus.STATUS_SUCCESS || store == null) return false;

                try
                {
                    if (store.CreateFile(out object handle, out _, norm, AccessMask.GENERIC_READ, 0,
                        ShareAccess.Read | ShareAccess.Write, CreateDisposition.FILE_OPEN, 0, null) != NTStatus.STATUS_SUCCESS)
                    {
                        return false;
                    }

                    try
                    {
                        return store.GetFileInformation(out FileInformation fi, handle, FileInformationClass.FileStandardInformation) == NTStatus.STATUS_SUCCESS &&
                               fi is FileStandardInformation std &&
                               std.EndOfFile > 0;
                    }
                    finally
                    {
                        store.CloseFile(handle);
                    }
                }
                finally
                {
                    store.Disconnect();
                }
            }
            catch
            {
                return false;
            }
            finally
            {
                if (client != null)
                {
                    try { client.Logoff(); } catch { }
                    try { client.Disconnect(); } catch { }
                }
            }
        }, ct);
    }

    public Task DeleteFileAsync(
        SambaServerConfig server,
        string shareName,
        string relativePath,
        CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            string norm = NormalizeSmbPath(relativePath);
            SMB2Client? client = null;
            try
            {
                client = ConnectAndLogin(server);
                var store = client.TreeConnect(shareName, out NTStatus treeStatus);
                if (treeStatus != NTStatus.STATUS_SUCCESS || store == null) return;

                try
                {
                    if (store.CreateFile(out object handle, out _, norm, AccessMask.DELETE | AccessMask.SYNCHRONIZE,
                        FileAttributes.Normal, ShareAccess.Delete, CreateDisposition.FILE_OPEN,
                        CreateOptions.FILE_NON_DIRECTORY_FILE | CreateOptions.FILE_SYNCHRONOUS_IO_NONALERT, null) == NTStatus.STATUS_SUCCESS)
                    {
                        try
                        {
                            store.SetFileInformation(handle, new FileDispositionInformation { DeletePending = true });
                        }
                        finally
                        {
                            store.CloseFile(handle);
                        }
                    }
                }
                finally
                {
                    store.Disconnect();
                }
            }
            finally
            {
                if (client != null)
                {
                    try { client.Logoff(); } catch { }
                    try { client.Disconnect(); } catch { }
                }
            }
        }, ct);
    }

    public async Task<Stream> OpenReadStreamAsync(
        SambaServerConfig server,
        string shareName,
        string relativePath,
        CancellationToken ct = default)
    {
        string tempFile = Path.Combine(Path.GetTempPath(), $"smb_dl_{Guid.NewGuid():N}_{Path.GetFileName(relativePath)}");
        await DownloadFileAsync(server, shareName, relativePath, tempFile, null, ct);
        return new FileStream(tempFile, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.DeleteOnClose);
    }
}
