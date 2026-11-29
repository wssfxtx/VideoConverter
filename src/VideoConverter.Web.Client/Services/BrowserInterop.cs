using System.Runtime.InteropServices.JavaScript;
using System.Runtime.Versioning;

namespace VideoConverter.Web.Client.Services;

[SupportedOSPlatform("browser")]
internal static partial class BrowserInterop
{
    [JSImport("globalThis.VideoConverterWeb.getBaseUrl")]
    internal static partial string GetBaseUrl();

    [JSImport("globalThis.VideoConverterWeb.getStorageItem")]
    internal static partial string? GetStorageItem(string key);

    [JSImport("globalThis.VideoConverterWeb.setStorageItem")]
    internal static partial void SetStorageItem(string key, string value);

    [JSImport("globalThis.VideoConverterWeb.triggerDownload")]
    internal static partial void TriggerDownload(string url);
}
