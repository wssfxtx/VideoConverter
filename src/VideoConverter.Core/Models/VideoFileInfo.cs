using System;

namespace VideoConverter.Models;

public class VideoFileInfo
{
    public string FilePath { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public long FileSizeBytes { get; set; }
    public TimeSpan Duration { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public string VideoCodec { get; set; } = string.Empty;
    public string AudioCodec { get; set; } = string.Empty;
    public double FrameRate { get; set; }
    public int BitrateKbps { get; set; }

    public int EffectiveBitrateKbps
    {
        get
        {
            if (BitrateKbps > 0) return BitrateKbps;
            if (FileSizeBytes > 0 && Duration.TotalSeconds > 0.1)
            {
                return (int)Math.Round(FileSizeBytes * 8.0 / Duration.TotalSeconds / 1000.0);
            }
            return 0;
        }
    }

    public string BitrateFormatted
    {
        get
        {
            int kbps = EffectiveBitrateKbps;
            if (kbps <= 0) return "--";
            return kbps >= 1000 ? $"{kbps / 1000.0:F1} Mbps" : $"{kbps} kbps";
        }
    }

    public string ResolutionText => (Width > 0 && Height > 0) ? $"{Width} × {Height}" : "未知";

    public string FileSizeFormatted => FormatByteSize(FileSizeBytes);

    public static string FormatByteSize(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F1} KB";
        if (bytes < 1024L * 1024 * 1024) return $"{bytes / (1024.0 * 1024):F1} MB";
        return $"{bytes / (1024.0 * 1024 * 1024):F2} GB";
    }
}
