using System;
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
            var capabilities = new PlatformCapabilities
            {
                SupportsLocalFilePaths = true,
                SupportsFolderPicker = true,
                SupportsLocalFolderOpen = OperatingSystem.IsWindows() || OperatingSystem.IsLinux(),
                SupportsCustomFFmpegPicker = true,
                SupportsBrowserUpload = false,
                SupportsServerDirectoryBrowser = false,
                SupportsDownloadOutput = false,
                SupportsWindowChrome = true,
                SupportsSamba = true,
                PlatformLabel = RuntimeInformation.OSDescription
            };

            var fileDiscovery = new FileDiscoveryService();
            var backend = new LocalTranscodeBackend(
                new HardwareDetectionService(),
                new FFmpegService(resolution),
                fileDiscovery,
                new ProcessSuspendService(),
                new FFmpegUpdateService(),
                capabilities,
                sambaService: new SambaService(fileDiscovery),
                settingsService: settingsService);

            var fileActions = new DesktopPlatformFileActions(() => mainWindow);
            return new MainViewModel(backend, fileActions, settingsService);
        };

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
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
