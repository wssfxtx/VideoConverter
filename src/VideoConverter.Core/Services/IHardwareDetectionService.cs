using System.Collections.Generic;
using VideoConverter.Models;

namespace VideoConverter.Services;

public interface IHardwareDetectionService
{
    HardwareDetectionResult DetectHardware();
}

public class HardwareDetectionResult
{
    public HardwareVendor RecommendedVendor { get; set; } = HardwareVendor.CPU;
    public string? RecommendedDeviceId { get; set; }
    public string DetectedGpuName { get; set; } = "未检测到支持的独立显卡";
    public List<HardwareOption> Options { get; set; } = new();
    public string StatusSummary { get; set; } = string.Empty;
}
