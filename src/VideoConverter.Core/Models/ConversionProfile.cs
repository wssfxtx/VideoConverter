namespace VideoConverter.Models;

public class HardwareOption
{
    public HardwareVendor Vendor { get; set; }
    public string? DeviceId { get; set; }
    public string DisplayName { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public bool IsDetected { get; set; }
    public bool IsEncodeSupported { get; set; }
    public bool IsDefault { get; set; }

    public string BadgeText => (Vendor, IsDetected, IsEncodeSupported) switch
    {
        (HardwareVendor.Nvidia, true, false) => "无NVENC",
        (HardwareVendor.Nvidia, _, _) => "NVENC",
        (HardwareVendor.AMD, _, _) => OperatingSystem.IsLinux() ? "VAAPI" : "AMF",
        (HardwareVendor.Intel, _, _) => OperatingSystem.IsLinux() ? "VAAPI" : "QSV",
        (HardwareVendor.CPU, _, _) => "CPU/SW",
        _ => "AUTO"
    };

    public override string ToString() => DisplayName;
}

public class ConversionProfile
{
    public VideoCodecType Codec { get; set; } = VideoCodecType.HEVC;
    public ContainerFormat Container { get; set; } = ContainerFormat.MP4;
    public ResolutionPreset Resolution { get; set; } = ResolutionPreset.Original;
    public int CustomLongEdge { get; set; } = 1920;
    public HardwareVendor Acceleration { get; set; } = HardwareVendor.Auto;
    public string? HardwareDeviceId { get; set; }
    public int Quality { get; set; } = 27; // CRF/CQ value (~2 Mbps default for HEVC 1080p)
    public string Preset { get; set; } = "medium";
    public bool CopyAudio { get; set; } = true;
    public bool MergeVideos { get; set; }
    public int? ForcedWidth { get; set; }
    public int? ForcedHeight { get; set; }
    public string? OutputDirectory { get; set; }
    public string OutputSuffix { get; set; } = "_converted";
    public bool OverwriteExisting { get; set; } = false;
    public bool SkipIfSourceBitrateLower { get; set; } = true;

    public static string NormalizeOutputSuffix(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "_converted";
        string cleaned = raw.Trim();
        foreach (char c in System.IO.Path.GetInvalidFileNameChars())
        {
            cleaned = cleaned.Replace(c.ToString(), string.Empty);
        }
        return string.IsNullOrWhiteSpace(cleaned) ? "_converted" : cleaned;
    }
}
