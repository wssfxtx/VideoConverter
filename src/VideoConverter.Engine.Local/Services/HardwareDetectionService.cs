using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Management;
using System.Runtime.Versioning;
using VideoConverter.Models;

namespace VideoConverter.Services;

public class HardwareDetectionService : IHardwareDetectionService
{
    public HardwareDetectionResult DetectHardware()
    {
        var result = new HardwareDetectionResult();
        bool hasNvidia = false;
        bool hasAmd = false;
        bool hasIntel = false;
        string gpuName = string.Empty;

        if (OperatingSystem.IsWindows())
        {
            DetectWindowsGpus(ref hasNvidia, ref hasAmd, ref hasIntel, ref gpuName);
        }
        else if (OperatingSystem.IsLinux())
        {
            DetectLinuxGpus(ref hasNvidia, ref hasAmd, ref hasIntel, ref gpuName);
        }

        bool amdRuntimeReady = hasAmd && IsAmdAmfRuntimeAvailable();
        bool nvidiaRuntimeReady = hasNvidia && IsNvidiaNvencRuntimeAvailable();
        bool intelRuntimeReady = hasIntel && IsIntelHardwareRuntimeAvailable();

        if (nvidiaRuntimeReady)
        {
            result.RecommendedVendor = HardwareVendor.Nvidia;
            result.DetectedGpuName = string.IsNullOrEmpty(gpuName) ? "NVIDIA GPU" : gpuName;
            result.StatusSummary = $"已启用 NVIDIA NVENC 硬件加速 ({result.DetectedGpuName})";
        }
        else if (amdRuntimeReady)
        {
            result.RecommendedVendor = HardwareVendor.AMD;
            result.DetectedGpuName = string.IsNullOrEmpty(gpuName) ? "AMD Radeon GPU" : gpuName;
            result.StatusSummary = OperatingSystem.IsLinux()
                ? $"已启用 AMD VAAPI 硬件加速 ({result.DetectedGpuName})"
                : $"已启用 AMD AMF 硬件加速 ({result.DetectedGpuName})";
        }
        else if (intelRuntimeReady)
        {
            result.RecommendedVendor = HardwareVendor.Intel;
            result.DetectedGpuName = string.IsNullOrEmpty(gpuName) ? "Intel GPU" : gpuName;
            result.StatusSummary = OperatingSystem.IsLinux()
                ? $"已启用 Intel QSV/VAAPI 硬件加速 ({result.DetectedGpuName})"
                : $"已启用 Intel QSV 硬件加速 ({result.DetectedGpuName})";
        }
        else
        {
            result.RecommendedVendor = HardwareVendor.CPU;
            result.DetectedGpuName = string.IsNullOrEmpty(gpuName) ? "无独显 / 虚拟机 / 容器环境" : gpuName;
            result.StatusSummary = hasAmd || hasNvidia || hasIntel
                ? $"检测到 {result.DetectedGpuName}，但硬件加速运行库未就绪，已安全选用多线程 CPU 软解/软编"
                : "未检测到支持的硬件加速显卡，默认启用高性能多线程 CPU 软解/软编";
        }

        result.Options.Add(new HardwareOption
        {
            Vendor = HardwareVendor.Auto,
            DisplayName = $"自动检测 (推荐: {GetVendorName(result.RecommendedVendor)})",
            Description = $"系统自动匹配最佳加速器，当前偏好: {GetVendorName(result.RecommendedVendor)}",
            IsDefault = true
        });

        result.Options.Add(new HardwareOption
        {
            Vendor = HardwareVendor.Nvidia,
            DisplayName = nvidiaRuntimeReady ? "NVIDIA NVENC (GeForce / RTX / Quadro)" : "NVIDIA NVENC (驱动未就绪)",
            Description = nvidiaRuntimeReady
                ? "基于 NVIDIA 硬件编码器，超高速度且画质出色"
                : OperatingSystem.IsLinux()
                    ? "未检测到 /dev/nvidia* 设备或 libnvidia-encode.so，建议使用 CPU"
                    : "未在系统检测到 nvencodeapi64.dll 驱动组件，建议使用 CPU",
            IsDetected = hasNvidia
        });

        result.Options.Add(new HardwareOption
        {
            Vendor = HardwareVendor.Intel,
            DisplayName = "Intel QuickSync / VAAPI (QSV / Arc / Iris)",
            Description = "基于 Intel 集成显卡或 Arc 独显加速",
            IsDetected = hasIntel
        });

        result.Options.Add(new HardwareOption
        {
            Vendor = HardwareVendor.AMD,
            DisplayName = amdRuntimeReady
                ? (OperatingSystem.IsLinux() ? "AMD VAAPI (Radeon / Linux DRM)" : "AMD AMF (Radeon RX / APU)")
                : (OperatingSystem.IsLinux() ? "AMD VAAPI (驱动/设备未就绪)" : "AMD AMF (驱动未就绪)"),
            Description = amdRuntimeReady
                ? "基于 AMD 硬件多媒体加速框架"
                : OperatingSystem.IsLinux()
                    ? "未在容器检测到 /dev/dri 渲染节点，建议使用 CPU"
                    : "未在系统检测到 amfrt64.dll 驱动组件（远程桌面或驱动缺失），建议使用 CPU",
            IsDetected = hasAmd
        });

        result.Options.Add(new HardwareOption
        {
            Vendor = HardwareVendor.CPU,
            DisplayName = "CPU 软件编码 (libx264 / libx265)",
            Description = "纯 CPU 多核运算，画质纯正，兼容性最强",
            IsDetected = true
        });

        return result;
    }

    [SupportedOSPlatform("windows")]
    private static void DetectWindowsGpus(ref bool hasNvidia, ref bool hasAmd, ref bool hasIntel, ref string gpuName)
    {
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT Name, Caption, VideoProcessor, AdapterRAM FROM Win32_VideoController");
            foreach (ManagementObject obj in searcher.Get())
            {
                string name = (obj["Name"]?.ToString() ?? string.Empty).ToLowerInvariant();
                string caption = (obj["Caption"]?.ToString() ?? string.Empty).ToLowerInvariant();
                string processor = (obj["VideoProcessor"]?.ToString() ?? string.Empty).ToLowerInvariant();
                string combined = $"{name} {caption} {processor}";

                if (combined.Contains("nvidia") || combined.Contains("geforce") || combined.Contains("quadro") || combined.Contains("rtx") || combined.Contains("gtx"))
                {
                    hasNvidia = true;
                    if (string.IsNullOrEmpty(gpuName)) gpuName = obj["Name"]?.ToString() ?? "NVIDIA Graphics";
                }
                else if (combined.Contains("amd") || combined.Contains("radeon") || combined.Contains("advanced micro devices"))
                {
                    hasAmd = true;
                    if (string.IsNullOrEmpty(gpuName)) gpuName = obj["Name"]?.ToString() ?? "AMD Radeon Graphics";
                }
                else if (combined.Contains("intel") && (combined.Contains("iris") || combined.Contains("arc") || combined.Contains("uhd") || combined.Contains("hd graphics")))
                {
                    hasIntel = true;
                    if (string.IsNullOrEmpty(gpuName)) gpuName = obj["Name"]?.ToString() ?? "Intel Graphics";
                }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"WMI query failed: {ex.Message}");
        }
    }

    private static void DetectLinuxGpus(ref bool hasNvidia, ref bool hasAmd, ref bool hasIntel, ref string gpuName)
    {
        try
        {
            if (File.Exists("/dev/nvidia0") || File.Exists("/dev/nvidiactl"))
            {
                hasNvidia = true;
                gpuName = "NVIDIA GPU (Linux Container)";
            }

            if (Directory.Exists("/sys/class/drm"))
            {
                foreach (var cardDir in Directory.EnumerateDirectories("/sys/class/drm", "card*"))
                {
                    string vendorFile = Path.Combine(cardDir, "device", "vendor");
                    if (!File.Exists(vendorFile)) continue;

                    string vendorId = File.ReadAllText(vendorFile).Trim().ToLowerInvariant();
                    if (vendorId == "0x10de")
                    {
                        hasNvidia = true;
                        if (string.IsNullOrEmpty(gpuName)) gpuName = "NVIDIA GPU (DRM)";
                    }
                    else if (vendorId == "0x1002")
                    {
                        hasAmd = true;
                        if (string.IsNullOrEmpty(gpuName)) gpuName = "AMD Radeon GPU (VAAPI)";
                    }
                    else if (vendorId == "0x8086")
                    {
                        hasIntel = true;
                        if (string.IsNullOrEmpty(gpuName)) gpuName = "Intel GPU (QSV/VAAPI)";
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Linux GPU probe failed: {ex.Message}");
        }
    }

    private static string GetVendorName(HardwareVendor vendor) => vendor switch
    {
        HardwareVendor.Nvidia => "NVIDIA NVENC",
        HardwareVendor.AMD => OperatingSystem.IsLinux() ? "AMD VAAPI" : "AMD AMF",
        HardwareVendor.Intel => "Intel QSV",
        HardwareVendor.CPU => "CPU 软编",
        _ => "自动推荐"
    };

    public static bool IsAmdAmfRuntimeAvailable()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                string sysDir = Environment.SystemDirectory;
                return File.Exists(Path.Combine(sysDir, "amfrt64.dll"));
            }

            if (OperatingSystem.IsLinux())
            {
                return File.Exists("/dev/dri/renderD128");
            }

            return false;
        }
        catch
        {
            return false;
        }
    }

    public static bool IsNvidiaNvencRuntimeAvailable()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                string sysDir = Environment.SystemDirectory;
                return File.Exists(Path.Combine(sysDir, "nvencodeapi64.dll"));
            }

            if (OperatingSystem.IsLinux())
            {
                return File.Exists("/dev/nvidia0") ||
                       File.Exists("/usr/lib/x86_64-linux-gnu/libnvidia-encode.so.1") ||
                       File.Exists("/usr/lib64/libnvidia-encode.so.1");
            }

            return false;
        }
        catch
        {
            return false;
        }
    }

    public static bool IsIntelHardwareRuntimeAvailable()
    {
        try
        {
            if (OperatingSystem.IsWindows()) return true;
            if (OperatingSystem.IsLinux()) return File.Exists("/dev/dri/renderD128");
            return false;
        }
        catch
        {
            return false;
        }
    }
}
