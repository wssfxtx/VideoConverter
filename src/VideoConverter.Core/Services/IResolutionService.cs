using System;

namespace VideoConverter.Services;

public interface IResolutionService
{
    string BuildScaleFilter(int maxLongEdge);
    (int width, int height) CalculateResolution(int origW, int origH, int maxLongEdge);
}

public class ResolutionService : IResolutionService
{
    public string BuildScaleFilter(int maxLongEdge)
    {
        if (maxLongEdge <= 0) return string.Empty;

        return $"scale='if(gte(iw,ih),min(iw,{maxLongEdge}),-2)':'if(gte(iw,ih),-2,min(ih,{maxLongEdge}))'";
    }

    public (int width, int height) CalculateResolution(int origW, int origH, int maxLongEdge)
    {
        if (origW <= 0 || origH <= 0 || maxLongEdge <= 0)
        {
            return (origW, origH);
        }

        int currentMax = Math.Max(origW, origH);
        if (currentMax <= maxLongEdge)
        {
            return (origW, origH);
        }

        double scale = (double)maxLongEdge / currentMax;
        int targetW = (int)Math.Round(origW * scale);
        int targetH = (int)Math.Round(origH * scale);

        if (targetW % 2 != 0) targetW -= 1;
        if (targetH % 2 != 0) targetH -= 1;

        return (Math.Max(2, targetW), Math.Max(2, targetH));
    }
}
