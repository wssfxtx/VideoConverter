using System.Runtime.Versioning;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Browser;
using Avalonia.Media;
using VideoConverter.ViewModels;
using VideoConverter.Web.Client.Services;

[assembly: SupportedOSPlatform("browser")]

namespace VideoConverter.Web.Client;

internal sealed partial class Program
{
    private static Task Main(string[] args)
    {
        App.MainViewModelFactory = () =>
        {
            string baseUrl = BrowserInterop.GetBaseUrl();
            var backend = new WebTranscodeBackend(baseUrl);
            var fileActions = new WebPlatformFileActions(backend);
            var settingsService = new WebAppSettingsService();
            return new MainViewModel(backend, fileActions, settingsService);
        };

        return BuildAvaloniaApp()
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
            .StartBrowserAppAsync("out");
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>();
}
