using System;
using System.Linq;
using Android.App;
using Android.Content.PM;
using Android.Runtime;
using Android.Util;
using Avalonia;
using Avalonia.Android;
using Avalonia.Media;
using VideoConverter.AndroidApp.Services;
using VideoConverter.Services;
using VideoConverter.ViewModels;

namespace VideoConverter.AndroidApp;

[Application]
public class MainApplication : AvaloniaAndroidApplication<App>
{
    public MainApplication(IntPtr javaReference, JniHandleOwnership transfer)
        : base(javaReference, transfer)
    {
    }

    public override void OnCreate()
    {
        AndroidEnvironment.UnhandledExceptionRaiser += (_, e) =>
            Log.Error("ApexVideoConverter", e.Exception?.ToString() ?? "Unhandled Android exception");
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            Log.Error("ApexVideoConverter", e.ExceptionObject?.ToString() ?? "Unhandled domain exception");

        App.MainViewModelFactory = () =>
        {
            try
            {
                var endpointStore = new AndroidServerEndpointStore(this);
                var endpoints = endpointStore.LoadEndpoints();
                string? activeId = endpointStore.GetActiveEndpointId();
                var active = endpoints.FirstOrDefault(e => e.Id == activeId)
                             ?? endpoints.FirstOrDefault(e => e.IsDefault)
                             ?? endpoints.FirstOrDefault();

                var backend = new AndroidTranscodeBackend(active?.Url);
                var fileActions = new AndroidPlatformFileActions(this, backend);
                var settingsService = new AndroidAppSettingsService(this);

                return new MainViewModel(
                    backend,
                    fileActions,
                    settingsService,
                    themeService: null,
                    autoInitialize: true,
                    serverEndpointStore: endpointStore,
                    appUpdateService: new AppUpdateService());
            }
            catch (Exception ex)
            {
                Log.Error("ApexVideoConverter", $"Startup initialization failed: {ex}");

                var endpointStore = new AndroidServerEndpointStore(this);
                var backend = new AndroidTranscodeBackend(null);
                var fileActions = new AndroidPlatformFileActions(this, backend);
                var settingsService = new AndroidAppSettingsService(this);

                return new MainViewModel(
                    backend,
                    fileActions,
                    settingsService,
                    themeService: null,
                    autoInitialize: false,
                    serverEndpointStore: endpointStore,
                    appUpdateService: new AppUpdateService())
                {
                    IsServerManagerOpen = true,
                    ServerManagerStatus = "启动配置异常，请重新添加并保存服务器地址",
                    StatusSummary = "启动配置异常，请检查服务器配置"
                };
            }
        };

        base.OnCreate();
    }

    protected override AppBuilder CustomizeAppBuilder(AppBuilder builder)
    {
        return base.CustomizeAppBuilder(builder)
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
            });
    }
}

[Activity(
    Label = "Apex VideoConverter",
    Theme = "@style/MyTheme.NoActionBar",
    MainLauncher = true,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.UiMode)]
public class MainActivity : AvaloniaMainActivity
{
}
