using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using VideoConverter.Services;

namespace VideoConverter.Desktop.Services;

public sealed class DesktopPlatformFileActions : IPlatformFileActions
{
    private readonly Func<Window?> _windowAccessor;

    public DesktopPlatformFileActions(Func<Window?> windowAccessor)
    {
        _windowAccessor = windowAccessor;
    }

    public async Task<IReadOnlyList<PickedInputFile>> PickVideoFilesAsync()
    {
        var win = _windowAccessor();
        if (win == null) return Array.Empty<PickedInputFile>();

        var files = await win.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "选择要转换的视频文件",
            AllowMultiple = true,
            FileTypeFilter = new[]
            {
                new FilePickerFileType("所有支持的视频文件")
                {
                    Patterns = new[] { "*.mp4", "*.mkv", "*.avi", "*.mov", "*.wmv", "*.flv", "*.webm", "*.ts", "*.m4v" }
                },
                new FilePickerFileType("所有文件") { Patterns = new[] { "*.*" } }
            }
        });

        if (files == null || files.Count == 0) return Array.Empty<PickedInputFile>();

        return files
            .Select(f => new PickedInputFile
            {
                FileName = f.Name,
                LocalPath = f.Path.LocalPath,
                OpenReadAsync = async _ => await f.OpenReadAsync()
            })
            .Where(x => !string.IsNullOrEmpty(x.LocalPath))
            .ToList();
    }

    public async Task<IReadOnlyList<string>> PickLocalFoldersAsync()
    {
        var win = _windowAccessor();
        if (win == null) return Array.Empty<string>();

        var folders = await win.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "选择包含视频的文件夹 (将自动递归扫描子文件夹)",
            AllowMultiple = true
        });

        if (folders == null || folders.Count == 0) return Array.Empty<string>();

        return folders.Select(f => f.Path.LocalPath).Where(p => !string.IsNullOrEmpty(p)).ToList();
    }

    public async Task<string?> PickOutputDirectoryAsync()
    {
        var win = _windowAccessor();
        if (win == null) return null;

        var folders = await win.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "选择转码输出目录 (留空则默认保存在源视频同目录)"
        });

        return folders != null && folders.Count > 0 ? folders[0].Path.LocalPath : null;
    }

    public async Task<string?> PickFFmpegExecutableAsync()
    {
        var win = _windowAccessor();
        if (win == null) return null;

        var files = await win.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "选择 FFmpeg 可执行文件路径",
            AllowMultiple = false,
            FileTypeFilter = new[]
            {
                new FilePickerFileType("FFmpeg 可执行文件") { Patterns = new[] { "ffmpeg.exe", "ffmpeg" } },
                new FilePickerFileType("所有文件") { Patterns = new[] { "*.*" } }
            }
        });

        return files != null && files.Count > 0 ? files[0].Path.LocalPath : null;
    }

    public Task OpenOrDownloadOutputAsync(string taskId, string outputPath)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                if (File.Exists(outputPath))
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = "explorer.exe",
                        Arguments = $"/select,\"{outputPath}\"",
                        UseShellExecute = true
                    });
                }
                else
                {
                    string dir = Path.GetDirectoryName(outputPath) ?? AppContext.BaseDirectory;
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = "explorer.exe",
                        Arguments = $"\"{dir}\"",
                        UseShellExecute = true
                    });
                }
            }
            else if (OperatingSystem.IsLinux())
            {
                string dir = Path.GetDirectoryName(outputPath) ?? AppContext.BaseDirectory;
                Process.Start(new ProcessStartInfo("xdg-open", dir) { UseShellExecute = true });
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to open folder: {ex.Message}");
        }

        return Task.CompletedTask;
    }
}
