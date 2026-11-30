using System;

namespace VideoConverter.Models;

/// <summary>
/// Estimates effective target video bitrate (kbps) consistently for UI preview and skip decisions.
/// </summary>
public static class BitrateEstimator
{
    public static int EstimateTargetBitrateKbps(ConversionProfile profile, VideoFileInfo? sourceInfo = null)
    {
        double baseKbps = 4800.0;
        double exponent = (23 - profile.Quality) / 6.0;
        double kbps = baseKbps * Math.Pow(2.0, exponent);

        if (profile.Codec == VideoCodecType.HEVC)
        {
            kbps *= 0.65;
        }

        double resFactor = ResolveResolutionFactor(profile, sourceInfo);
        return Math.Max(1, (int)Math.Round(kbps * resFactor));
    }

    public static (double MinKbps, double MaxKbps) EstimateRangeKbps(ConversionProfile profile, VideoFileInfo? sourceInfo = null)
    {
        double nominal = EstimateTargetBitrateKbps(profile, sourceInfo);
        return (nominal * 0.85, nominal * 1.25);
    }

    public static double ResolveResolutionFactor(ConversionProfile profile, VideoFileInfo? sourceInfo = null)
    {
        int selectedLongEdge = profile.Resolution switch
        {
            ResolutionPreset.P2160_4K => 3840,
            ResolutionPreset.P1440_2K => 2560,
            ResolutionPreset.P1080_FHD => 1920,
            ResolutionPreset.P720_HD => 1280,
            ResolutionPreset.Custom => Math.Max(128, profile.CustomLongEdge),
            _ => 0
        };

        int sourceLongEdge = sourceInfo != null && sourceInfo.Width > 0 && sourceInfo.Height > 0
            ? Math.Max(sourceInfo.Width, sourceInfo.Height)
            : 0;

        if (selectedLongEdge == 0)
        {
            return sourceLongEdge > 0 ? ComputeFactorForLongEdge(sourceLongEdge) : 1.0;
        }

        // Fixed resolution preserves original dimensions whenever source <= chosen resolution
        int effectiveLongEdge = sourceLongEdge > 0
            ? Math.Min(sourceLongEdge, selectedLongEdge)
            : selectedLongEdge;

        return ComputeFactorForLongEdge(effectiveLongEdge);
    }

    public static double ComputeFactorForLongEdge(int longEdge)
    {
        if (longEdge <= 0) return 1.0;
        if (longEdge <= 1280)
        {
            double ratio = (longEdge * longEdge) / (1280.0 * 1280.0);
            return Math.Clamp(0.55 * ratio, 0.25, 0.55);
        }
        if (longEdge <= 1920)
        {
            double t = (longEdge - 1280.0) / (1920.0 - 1280.0);
            return 0.55 + t * (1.0 - 0.55);
        }
        if (longEdge <= 2560)
        {
            double t = (longEdge - 1920.0) / (2560.0 - 1920.0);
            return 1.0 + t * (1.85 - 1.0);
        }
        if (longEdge <= 3840)
        {
            double t = (longEdge - 2560.0) / (3840.0 - 2560.0);
            return 1.85 + t * (3.5 - 1.85);
        }
        return Math.Clamp(3.5 * ((longEdge * (double)longEdge) / (3840.0 * 3840.0)), 3.5, 4.5);
    }
}
