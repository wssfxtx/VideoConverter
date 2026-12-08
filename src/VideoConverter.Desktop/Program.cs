using System;
using System.Linq;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using VideoConverter.Desktop.Services;
using VideoConverter.Models;
using VideoConverter.Services;
using VideoConverter.ViewModels;

namespace VideoConverter.Desktop;

sealed class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        Window? mainWindow = null;

        App.DesktopMainWindowFactory = vm =>
        {
            mainWindow = new MainWindow(vm);
            return mainWindow;
        };

        App.MainViewModelFactory = () =>
        {
            var resolution = new ResolutionService();
            var settingsService = new AppSettingsService();
            var capabilities = CreateDesktopCapabilities();

            var fileDiscovery = new FileDiscoveryService();
            var localBackend = new LocalTranscodeBackend(
                new HardwareDetectionService(),
                new FFmpegService(resolution),
                fileDiscovery,
                new ProcessSuspendService(),
                new FFmpegUpdateService(),
                capabilities,
                sambaService: new SambaService(fileDiscovery),
                settingsService: settingsService);

            var endpointStore = new DesktopServerEndpointStore();
            var endpoints = endpointStore.LoadEndpoints();
            string? activeId = endpointStore.GetActiveEndpointId();
            string? initialRemoteUrl = string.Equals(activeId, "__local__", StringComparison.Ordinal) || string.IsNullOrWhiteSpace(activeId)
                ? null
                : endpoints.FirstOrDefault(e => e.Id == activeId)?.Url;

            var hybridBackend = new DesktopHybridTranscodeBackend(localBackend, initialRemoteUrl);
            var fileActions = new DesktopPlatformFileActions(
                () => mainWindow,
                () => hybridBackend,
                () => hybridBackend.IsRemoteMode);

            return new MainViewModel(
                hybridBackend,
                fileActions,
                settingsService,
                themeService: null,
                autoInitialize: true,
                serverEndpointStore: endpointStore,
                appUpdateService: new AppUpdateService());
        };

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    private static PlatformCapabilities CreateDesktopCapabilities()
    {
        bool supportsLocalFolderOpen = OperatingSystem.IsWindows()
            || OperatingSystem.IsLinux()
            || OperatingSystem.IsMacOS();

        return new PlatformCapabilities
        {
            SupportsLocalFilePaths = true,
            SupportsFolderPicker = true,
            SupportsLocalFolderOpen = supportsLocalFolderOpen,
            SupportsCustomFFmpegPicker = true,
            SupportsBrowserUpload = false,
            SupportsServerDirectoryBrowser = false,
            SupportsDownloadOutput = false,
            SupportsWindowChrome = true,
            SupportsSamba = true,
            SupportsServerSwitch = true,
            SupportsAppUpdate = true,
            AppUpdatePlatform = OperatingSystem.IsWindows()
                ? AppUpdatePlatform.Windows
                : OperatingSystem.IsMacOS()
                    ? AppUpdatePlatform.MacOS
                    : AppUpdatePlatform.Linux,
            PlatformLabel = $"Desktop · {RuntimeInformation.OSDescription} ({RuntimeInformation.ProcessArchitecture})"
        };
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .With(new FontManagerOptions
            {
                FontFallbacks = new[]
                {
                    new FontFallback
                    {
                        FontFamily = new FontFamily("avares://VideoConverter.UI/Assets/Fonts#Noto Sans SC")
                    }
                }
            })
            .LogToTrace();
}
