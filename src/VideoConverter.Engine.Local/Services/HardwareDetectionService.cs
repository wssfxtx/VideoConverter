using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.Versioning;
using VideoConverter.Models;

namespace VideoConverter.Services;

public class HardwareDetectionService : IHardwareDetectionService
{
    private sealed class DetectedGpuDevice
    {
        public HardwareVendor Vendor { get; init; }
        public string Name { get; init; } = string.Empty;
        public string? DeviceId { get; init; }
        public bool RuntimeReady { get; set; }
        public bool EncodeSupported { get; set; }
        public string StatusNote { get; set; } = string.Empty;
    }

    private static readonly ConcurrentDictionary<string, (bool EncodeOk, string Note)> ProbeCache = new(StringComparer.OrdinalIgnoreCase);

    public HardwareDetectionResult DetectHardware() => DetectHardware(null);

    public HardwareDetectionResult DetectHardware(string? ffmpegPathOverride)
    {
        var result = new HardwareDetectionResult();
        string? ffmpegPath = !string.IsNullOrWhiteSpace(ffmpegPathOverride) && File.Exists(ffmpegPathOverride)
            ? ffmpegPathOverride
            : new FFmpegService(new ResolutionService()).FindFFmpeg();

        var detectedGpus = OperatingSystem.IsWindows()
            ? DetectWindowsGpus()
            : OperatingSystem.IsLinux()
                ? DetectLinuxGpus()
                : new List<DetectedGpuDevice>();

        foreach (var gpu in detectedGpus)
        {
            EvaluateGpuCapability(gpu, ffmpegPath);
        }

        var recommended = ChooseRecommendedGpu(detectedGpus);
        if (recommended != null)
        {
            result.RecommendedVendor = recommended.Vendor;
            result.RecommendedDeviceId = recommended.DeviceId;
            result.DetectedGpuName = recommended.Name;
            string accelLabel = GetVendorName(recommended.Vendor);
            string devSuffix = string.IsNullOrWhiteSpace(recommended.DeviceId) ? string.Empty : $" [{recommended.DeviceId}]";
            result.StatusSummary = $"已启用 {accelLabel} 硬件加速 ({recommended.Name}{devSuffix})";
        }
        else
        {
            result.RecommendedVendor = HardwareVendor.CPU;
            result.RecommendedDeviceId = null;
            result.DetectedGpuName = detectedGpus.Count > 0
                ? string.Join(" / ", detectedGpus.Select(g => g.Name))
                : "无独显 / 虚拟机 / 容器环境";
            result.StatusSummary = detectedGpus.Count > 0
                ? $"检测到 {result.DetectedGpuName}，但当前驱动或显卡硬件不支持视频编码加速，已安全选用多线程 CPU 软解/软编"
                : "未检测到支持的硬件加速显卡，默认启用高性能多线程 CPU 软解/软编";
        }

        string autoLabel = recommended != null
            ? $"{recommended.Name} ({GetVendorName(recommended.Vendor)})"
            : "CPU 软编";

        result.Options.Add(new HardwareOption
        {
            Vendor = HardwareVendor.Auto,
            DeviceId = recommended?.DeviceId,
            DisplayName = $"自动检测 (推荐: {autoLabel})",
            Description = recommended != null
                ? $"自动选用最佳可用 GPU: {recommended.Name} ({recommended.DeviceId ?? "默认设备"})"
                : "当前无可用硬件编码器，自动回退至 CPU 软编",
            IsDetected = true,
            IsEncodeSupported = true,
            IsDefault = true
        });

        foreach (var gpu in detectedGpus)
        {
            string devText = FormatDeviceLabel(gpu);
            string stateText = gpu.EncodeSupported ? "硬件加速就绪" : gpu.StatusNote;
            result.Options.Add(new HardwareOption
            {
                Vendor = gpu.Vendor,
                DeviceId = gpu.DeviceId,
                DisplayName = $"{gpu.Name}{devText} · {stateText}",
                Description = gpu.EncodeSupported
                    ? $"{GetVendorName(gpu.Vendor)} 设备 {gpu.DeviceId ?? "默认"} 已通过编码能力校验，可直接硬件转码"
                    : $"{gpu.StatusNote}（若强行选用，将自动安全回退 CPU 软编）",
                IsDetected = true,
                IsEncodeSupported = gpu.EncodeSupported
            });
        }

        EnsureVendorOptionExists(result.Options, HardwareVendor.Nvidia, detectedGpus.Any(g => g.Vendor == HardwareVendor.Nvidia));
        EnsureVendorOptionExists(result.Options, HardwareVendor.Intel, detectedGpus.Any(g => g.Vendor == HardwareVendor.Intel));
        EnsureVendorOptionExists(result.Options, HardwareVendor.AMD, detectedGpus.Any(g => g.Vendor == HardwareVendor.AMD));

        result.Options.Add(new HardwareOption
        {
            Vendor = HardwareVendor.CPU,
            DisplayName = "CPU 软件编码 (libx264 / libx265)",
            Description = "纯 CPU 多核运算，画质纯正，兼容性最强",
            IsDetected = true,
            IsEncodeSupported = true
        });

        return result;
    }

    private static string FormatDeviceLabel(DetectedGpuDevice gpu)
    {
        if (string.IsNullOrWhiteSpace(gpu.DeviceId)) return string.Empty;
        if (gpu.Vendor == HardwareVendor.Nvidia && int.TryParse(gpu.DeviceId, out _))
        {
            return $" (GPU #{gpu.DeviceId})";
        }
        return $" ({gpu.DeviceId})";
    }

    private static void EnsureVendorOptionExists(List<HardwareOption> options, HardwareVendor vendor, bool alreadyPresent)
    {
        if (alreadyPresent) return;

        options.Add(vendor switch
        {
            HardwareVendor.Nvidia => new HardwareOption
            {
                Vendor = HardwareVendor.Nvidia,
                DisplayName = "NVIDIA NVENC (未检测到显卡或驱动)",
                Description = OperatingSystem.IsLinux()
                    ? "未在容器检测到 /dev/nvidia* 设备或 libnvidia-encode.so"
                    : "未检测到 NVIDIA 显卡或 nvencodeapi64.dll 驱动组件",
                IsDetected = false,
                IsEncodeSupported = false
            },
            HardwareVendor.Intel => new HardwareOption
            {
                Vendor = HardwareVendor.Intel,
                DisplayName = OperatingSystem.IsLinux() ? "Intel VAAPI (未检测到渲染节点)" : "Intel QuickSync (未检测到核显/Arc)",
                Description = OperatingSystem.IsLinux()
                    ? "未检测到 Intel DRM 渲染节点 (/dev/dri/renderD*)"
                    : "未在系统检测到 Intel 集成显卡或 Arc 独显",
                IsDetected = false,
                IsEncodeSupported = false
            },
            _ => new HardwareOption
            {
                Vendor = HardwareVendor.AMD,
                DisplayName = OperatingSystem.IsLinux() ? "AMD VAAPI (未检测到显卡)" : "AMD AMF (未检测到显卡)",
                Description = OperatingSystem.IsLinux()
                    ? "未检测到 AMD DRM 渲染节点 (/dev/dri/renderD*)"
                    : "未检测到 AMD 显卡或 amfrt64.dll 驱动组件",
                IsDetected = false,
                IsEncodeSupported = false
            }
        });
    }

    private static DetectedGpuDevice? ChooseRecommendedGpu(IReadOnlyList<DetectedGpuDevice> gpus)
    {
        HardwareVendor[] priority = { HardwareVendor.Nvidia, HardwareVendor.AMD, HardwareVendor.Intel };
        foreach (var vendor in priority)
        {
            var candidate = gpus.FirstOrDefault(g => g.Vendor == vendor && g.EncodeSupported);
            if (candidate != null) return candidate;
        }
        return null;
    }

    [SupportedOSPlatform("windows")]
    private static List<DetectedGpuDevice> DetectWindowsGpus()
    {
        var list = new List<DetectedGpuDevice>();
        int nvidiaIdx = 0;
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT Name, Caption, VideoProcessor FROM Win32_VideoController");
            foreach (ManagementObject obj in searcher.Get())
            {
                string rawName = obj["Name"]?.ToString() ?? "Unknown GPU";
                string lower = $"{rawName} {obj["Caption"]} {obj["VideoProcessor"]}".ToLowerInvariant();

                if (lower.Contains("nvidia") || lower.Contains("geforce") || lower.Contains("quadro") || lower.Contains("rtx") || lower.Contains("gtx") || lower.Contains("p104") || lower.Contains("tesla"))
                {
                    list.Add(new DetectedGpuDevice
                    {
                        Vendor = HardwareVendor.Nvidia,
                        Name = rawName,
                        DeviceId = (nvidiaIdx++).ToString(),
                        RuntimeReady = IsNvidiaNvencRuntimeAvailable()
                    });
                }
                else if (lower.Contains("amd") || lower.Contains("radeon") || lower.Contains("advanced micro devices"))
                {
                    list.Add(new DetectedGpuDevice
                    {
                        Vendor = HardwareVendor.AMD,
                        Name = rawName,
                        RuntimeReady = IsAmdAmfRuntimeAvailable()
                    });
                }
                else if (lower.Contains("intel") && (lower.Contains("iris") || lower.Contains("arc") || lower.Contains("uhd") || lower.Contains("hd graphics")))
                {
                    list.Add(new DetectedGpuDevice
                    {
                        Vendor = HardwareVendor.Intel,
                        Name = rawName,
                        RuntimeReady = IsIntelHardwareRuntimeAvailable()
                    });
                }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"WMI query failed: {ex.Message}");
        }
        return list;
    }

    private static List<DetectedGpuDevice> DetectLinuxGpus()
    {
        var list = new List<DetectedGpuDevice>();
        try
        {
            // 1. Enumerate DRM render nodes (/dev/dri/renderD128, renderD129, ...)
            if (Directory.Exists("/sys/class/drm"))
            {
                var renderDirs = Directory.EnumerateDirectories("/sys/class/drm", "renderD*")
                    .OrderBy(d => d, StringComparer.OrdinalIgnoreCase);

                foreach (var renderDir in renderDirs)
                {
                    string renderName = Path.GetFileName(renderDir);
                    string devPath = $"/dev/dri/{renderName}";
                    if (!File.Exists(devPath)) continue;

                    string vendorFile = Path.Combine(renderDir, "device", "vendor");
                    if (!File.Exists(vendorFile)) continue;

                    string vendorId = File.ReadAllText(vendorFile).Trim().ToLowerInvariant();
                    string deviceIdHex = File.Exists(Path.Combine(renderDir, "device", "device"))
                        ? File.ReadAllText(Path.Combine(renderDir, "device", "device")).Trim().ToLowerInvariant()
                        : string.Empty;

                    // Ignore NVIDIA DRM render node here — handled explicitly via NVIDIA driver / nvidia-smi below
                    if (vendorId == "0x8086")
                    {
                        list.Add(new DetectedGpuDevice
                        {
                            Vendor = HardwareVendor.Intel,
                            Name = ResolveLinuxIntelGpuName(deviceIdHex, renderDir),
                            DeviceId = devPath,
                            RuntimeReady = true
                        });
                    }
                    else if (vendorId == "0x1002")
                    {
                        list.Add(new DetectedGpuDevice
                        {
                            Vendor = HardwareVendor.AMD,
                            Name = ResolveLinuxAmdGpuName(deviceIdHex, renderDir),
                            DeviceId = devPath,
                            RuntimeReady = true
                        });
                    }
                }
            }

            // 2. Enumerate NVIDIA GPUs via nvidia-smi or /dev/nvidia[0-9]
            var nvidiaGpus = QueryLinuxNvidiaSmiGpus();
            if (nvidiaGpus.Count > 0)
            {
                bool runtimeReady = IsNvidiaNvencRuntimeAvailable();
                foreach (var (idx, name) in nvidiaGpus)
                {
                    list.Add(new DetectedGpuDevice
                    {
                        Vendor = HardwareVendor.Nvidia,
                        Name = name,
                        DeviceId = idx,
                        RuntimeReady = runtimeReady
                    });
                }
            }
            else
            {
                for (int i = 0; i < 8; i++)
                {
                    if (!File.Exists($"/dev/nvidia{i}")) continue;
                    list.Add(new DetectedGpuDevice
                    {
                        Vendor = HardwareVendor.Nvidia,
                        Name = $"NVIDIA GPU #{i}",
                        DeviceId = i.ToString(),
                        RuntimeReady = IsNvidiaNvencRuntimeAvailable()
                    });
                }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Linux GPU probe failed: {ex.Message}");
        }
        return list;
    }

    private static List<(string Index, string Name)> QueryLinuxNvidiaSmiGpus()
    {
        var result = new List<(string, string)>();
        try
        {
            using var proc = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = "nvidia-smi",
                    Arguments = "--query-gpu=index,name --format=csv,noheader",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                }
            };
            proc.Start();
            if (!proc.WaitForExit(1500))
            {
                try { proc.Kill(); } catch { }
                return result;
            }
            if (proc.ExitCode != 0) return result;

            string output = proc.StandardOutput.ReadToEnd();
            foreach (var rawLine in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = rawLine.Split(',', 2);
                if (parts.Length == 2)
                {
                    result.Add((parts[0].Trim(), parts[1].Trim()));
                }
            }
        }
        catch
        {
            // nvidia-smi unavailable inside container without host bind mount
        }
        return result;
    }

    private static string ResolveLinuxIntelGpuName(string deviceIdHex, string renderDir)
    {
        return deviceIdHex switch
        {
            "0x3e96" => "Intel UHD Graphics P630",
            "0x3e92" or "0x3e98" or "0x3e9b" => "Intel UHD Graphics 630",
            "0x9bc5" or "0x9bc8" => "Intel UHD Graphics 630 (10th Gen)",
            "0x4680" or "0x4690" or "0xa780" => "Intel UHD Graphics 770",
            "0x56a0" or "0x56a1" or "0x56a5" or "0x56a6" => "Intel Arc GPU",
            _ => TryReadPciDescription(renderDir) ?? (string.IsNullOrEmpty(deviceIdHex) ? "Intel GPU (VAAPI)" : $"Intel GPU ({deviceIdHex})")
        };
    }

    private static string ResolveLinuxAmdGpuName(string deviceIdHex, string renderDir)
    {
        return TryReadPciDescription(renderDir) ?? (string.IsNullOrEmpty(deviceIdHex) ? "AMD Radeon GPU (VAAPI)" : $"AMD Radeon ({deviceIdHex})");
    }

    private static string? TryReadPciDescription(string renderDir)
    {
        try
        {
            string ueventPath = Path.Combine(renderDir, "device", "uevent");
            if (!File.Exists(ueventPath)) return null;
            string? slot = File.ReadLines(ueventPath)
                .FirstOrDefault(l => l.StartsWith("PCI_SLOT_NAME=", StringComparison.OrdinalIgnoreCase))
                ?.Substring("PCI_SLOT_NAME=".Length)
                .Trim();
            if (string.IsNullOrWhiteSpace(slot)) return null;

            using var proc = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = "lspci",
                    Arguments = $"-s {slot}",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                }
            };
            proc.Start();
            if (!proc.WaitForExit(1000)) { try { proc.Kill(); } catch { } return null; }
            if (proc.ExitCode != 0) return null;

            string line = proc.StandardOutput.ReadToEnd().Trim();
            int colonIdx = line.IndexOf(": ", StringComparison.Ordinal);
            return colonIdx > 0 ? line.Substring(colonIdx + 2).Trim() : null;
        }
        catch
        {
            return null;
        }
    }

    private static void EvaluateGpuCapability(DetectedGpuDevice gpu, string? ffmpegPath)
    {
        if (!gpu.RuntimeReady)
        {
            gpu.EncodeSupported = false;
            gpu.StatusNote = gpu.Vendor == HardwareVendor.Nvidia
                ? (OperatingSystem.IsLinux() ? "缺少 libnvidia-encode.so 或设备挂载" : "缺少 NVIDIA 编码驱动组件")
                : "驱动或渲染设备未就绪";
            return;
        }

        if (string.IsNullOrWhiteSpace(ffmpegPath) || !File.Exists(ffmpegPath))
        {
            gpu.EncodeSupported = true;
            gpu.StatusNote = "驱动就绪 (待检测 FFmpeg)";
            return;
        }

        string cacheKey = $"{ffmpegPath}|{gpu.Vendor}|{gpu.DeviceId ?? string.Empty}";
        var (ok, note) = ProbeCache.GetOrAdd(cacheKey, _ => ProbeEncoderWithFFmpeg(ffmpegPath, gpu));
        gpu.EncodeSupported = ok;
        gpu.StatusNote = note;
    }

    private static (bool EncodeOk, string Note) ProbeEncoderWithFFmpeg(string ffmpegPath, DetectedGpuDevice gpu)
    {
        string args = gpu.Vendor switch
        {
            HardwareVendor.Intel or HardwareVendor.AMD when OperatingSystem.IsLinux() =>
                $"-hide_banner -f lavfi -i testsrc=duration=0.1:size=256x256:rate=10 -vaapi_device {gpu.DeviceId ?? "/dev/dri/renderD128"} -vf format=nv12,hwupload -c:v h264_vaapi -f null -",
            HardwareVendor.Nvidia =>
                $"-hide_banner -f lavfi -i testsrc=duration=0.1:size=256x256:rate=10 {(int.TryParse(gpu.DeviceId, out int idx) ? $"-gpu {idx} " : "")}-c:v h264_nvenc -f null -",
            HardwareVendor.Intel when OperatingSystem.IsWindows() =>
                "-hide_banner -f lavfi -i testsrc=duration=0.1:size=256x256:rate=10 -c:v h264_qsv -f null -",
            HardwareVendor.AMD when OperatingSystem.IsWindows() =>
                "-hide_banner -f lavfi -i testsrc=duration=0.1:size=256x256:rate=10 -c:v h264_amf -f null -",
            _ => string.Empty
        };

        if (string.IsNullOrEmpty(args))
        {
            return (gpu.RuntimeReady, "硬件加速就绪");
        }

        try
        {
            using var proc = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = ffmpegPath,
                    Arguments = args,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                }
            };
            proc.Start();
            string stderr = proc.StandardError.ReadToEnd();
            if (!proc.WaitForExit(5000))
            {
                try { proc.Kill(); } catch { }
                return (false, "硬件探测超时");
            }

            if (proc.ExitCode == 0)
            {
                return (true, "编码可用");
            }

            if (gpu.Vendor == HardwareVendor.Nvidia &&
                (stderr.Contains("unsupported device", StringComparison.OrdinalIgnoreCase) ||
                 stderr.Contains("No capable devices found", StringComparison.OrdinalIgnoreCase)))
            {
                return (false, "显卡硬件/驱动不支持 NVENC 编码 (如 P104 计算卡)");
            }

            if (gpu.Vendor == HardwareVendor.Nvidia && stderr.Contains("Cannot load libnvidia-encode", StringComparison.OrdinalIgnoreCase))
            {
                return (false, "容器缺少 libnvidia-encode.so 驱动映射");
            }

            return (false, "当前编码器不可用");
        }
        catch
        {
            return (false, "编码能力检测失败");
        }
    }

    private static string GetVendorName(HardwareVendor vendor) => vendor switch
    {
        HardwareVendor.Nvidia => "NVIDIA NVENC",
        HardwareVendor.AMD => OperatingSystem.IsLinux() ? "AMD VAAPI" : "AMD AMF",
        HardwareVendor.Intel => OperatingSystem.IsLinux() ? "Intel VAAPI" : "Intel QSV",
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
                bool hasDevice = File.Exists("/dev/nvidia0");
                bool hasLib = File.Exists("/app/nvidia-libs/libnvidia-encode.so.1") ||
                              File.Exists("/usr/lib/x86_64-linux-gnu/libnvidia-encode.so.1") ||
                              File.Exists("/usr/lib64/libnvidia-encode.so.1");
                return hasDevice && hasLib;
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
