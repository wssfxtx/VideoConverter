namespace VideoConverter.Models;

public enum VideoCodecType
{
    HEVC,
    H264
}

public enum ContainerFormat
{
    MP4,
    MKV
}

public enum ResolutionPreset
{
    Original = 0,
    P2160_4K = 3840,
    P1440_2K = 2560,
    P1080_FHD = 1920,
    P720_HD = 1280,
    Custom = -1
}

public enum HardwareVendor
{
    Auto,
    Nvidia,
    Intel,
    AMD,
    CPU
}

public enum ConversionTaskStatus
{
    Ready = 0,
    Processing = 1,
    Paused = 2,
    Completed = 3,
    Failed = 4,
    Cancelled = 5,
    Skipped = 6
}
