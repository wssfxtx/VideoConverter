using System;
using System.Linq;
using Android.App;
using Android.Content.PM;
using Android.Runtime;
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
        App.MainViewModelFactory = () =>
        {
            var endpointStore = new AndroidServerEndpointStore();
            var endpoints = endpointStore.LoadEndpoints();
            string? activeId = endpointStore.GetActiveEndpointId();
            var active = endpoints.FirstOrDefault(e => e.Id == activeId)
                         ?? endpoints.FirstOrDefault(e => e.IsDefault)
                         ?? endpoints.FirstOrDefault();

            var backend = new AndroidTranscodeBackend(active?.Url);
            var fileActions = new AndroidPlatformFileActions(this, backend);
            var settingsService = new AndroidAppSettingsService();

            return new MainViewModel(
                backend,
                fileActions,
                settingsService,
                themeService: null,
                autoInitialize: true,
                serverEndpointStore: endpointStore,
                appUpdateService: new AppUpdateService());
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
