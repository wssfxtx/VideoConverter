namespace VideoConverter.Models;

public class HardwareOption
{
    public HardwareVendor Vendor { get; set; }
    public string DisplayName { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public bool IsDetected { get; set; }
    public bool IsDefault { get; set; }

    public string BadgeText => Vendor switch
    {
        HardwareVendor.Nvidia => "NVENC",
        HardwareVendor.AMD => "AMF",
        HardwareVendor.Intel => "QSV",
        HardwareVendor.CPU => "CPU/SW",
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
    public int Quality { get; set; } = 27; // CRF/CQ value (~2 Mbps default for HEVC 1080p)
    public string Preset { get; set; } = "medium";
    public bool CopyAudio { get; set; } = true;
    public string? OutputDirectory { get; set; }
    public bool OverwriteExisting { get; set; } = false;
}
