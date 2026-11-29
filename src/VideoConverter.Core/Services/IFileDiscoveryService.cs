using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace VideoConverter.Services;

public interface IFileDiscoveryService
{
    IReadOnlyList<string> FindVideoFiles(string path, bool recursive = true);
    string GenerateOutputPath(string sourcePath, string targetExtension, string? outputDir = null);
    bool IsSupportedVideoFile(string filePath);
}

public class FileDiscoveryService : IFileDiscoveryService
{
    private static readonly HashSet<string> SupportedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mkv", ".avi", ".mov", ".wmv", ".flv", ".webm",
        ".ts", ".m4v", ".rmvb", ".3gp", ".vob", ".mts", ".m2ts", ".f4v"
    };

    public bool IsSupportedVideoFile(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return false;
        string ext = Path.GetExtension(filePath);
        return SupportedExtensions.Contains(ext);
    }

    public IReadOnlyList<string> FindVideoFiles(string path, bool recursive = true)
    {
        var result = new List<string>();

        if (File.Exists(path))
        {
            if (IsSupportedVideoFile(path))
            {
                result.Add(path);
            }
            return result;
        }

        if (Directory.Exists(path))
        {
            try
            {
                var searchOption = recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
                var files = Directory.EnumerateFiles(path, "*.*", searchOption)
                                     .Where(IsSupportedVideoFile)
                                     .ToList();
                result.AddRange(files);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to enumerate directory {path}: {ex.Message}");
            }
        }

        return result;
    }

    public string GenerateOutputPath(string sourcePath, string targetExtension, string? outputDir = null)
    {
        string dir = string.IsNullOrWhiteSpace(outputDir)
            ? Path.GetDirectoryName(sourcePath) ?? AppContext.BaseDirectory
            : outputDir;

        string baseName = Path.GetFileNameWithoutExtension(sourcePath);
        string ext = targetExtension.TrimStart('.');
        string candidate = Path.Combine(dir, $"{baseName}_converted.{ext}");

        int counter = 1;
        while (File.Exists(candidate))
        {
            candidate = Path.Combine(dir, $"{baseName}_converted_{counter}.{ext}");
            counter++;
        }

        return candidate;
    }
}
