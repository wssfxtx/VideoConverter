using System.Collections.Generic;

namespace VideoConverter.Models;

public class SambaServerConfig
{
    public string Id { get; set; } = System.Guid.NewGuid().ToString("N");
    public string Name { get; set; } = string.Empty;
    public string Host { get; set; } = string.Empty;
    public int Port { get; set; } = 445;
    public string ShareName { get; set; } = string.Empty;
    public string BasePath { get; set; } = string.Empty;
    public string Username { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
    public string Domain { get; set; } = string.Empty;
}

public class SambaDirectoryEntry
{
    public string Name { get; set; } = string.Empty;
    public string ShareName { get; set; } = string.Empty;
    public string RelativePath { get; set; } = string.Empty;
    public string FullSambaUri { get; set; } = string.Empty;
    public bool IsShare { get; set; }
    public bool IsDirectory { get; set; }
    public bool IsVideo { get; set; }
    public long SizeBytes { get; set; }
}

public class SambaDirectoryListing
{
    public string ServerId { get; set; } = string.Empty;
    public string ServerName { get; set; } = string.Empty;
    public string ShareName { get; set; } = string.Empty;
    public string CurrentPath { get; set; } = string.Empty;
    public string? ParentShareName { get; set; }
    public string? ParentPath { get; set; }
    public List<SambaDirectoryEntry> Entries { get; set; } = new();
}

public class SambaConnectionTestResult
{
    public bool Success { get; set; }
    public string Message { get; set; } = string.Empty;
    public List<string> Shares { get; set; } = new();
}

public class AddSambaPathsRequest
{
    public string ServerId { get; set; } = string.Empty;
    public string ShareName { get; set; } = string.Empty;
    public List<string> Paths { get; set; } = new();
    public ConversionProfile Profile { get; set; } = new();
    public bool SaveToSourceDirectory { get; set; } = true;
    public string? OutputDirectory { get; set; }
}
