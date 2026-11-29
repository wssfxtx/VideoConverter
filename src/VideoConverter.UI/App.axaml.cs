using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using VideoConverter.ViewModels;
using VideoConverter.Views;

namespace VideoConverter;

public partial class App : Application
{
    public static Func<MainViewModel>? MainViewModelFactory { get; set; }
    public static Func<MainViewModel, Window>? DesktopMainWindowFactory { get; set; }

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (MainViewModelFactory != null)
        {
            var vm = MainViewModelFactory();

            if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop && DesktopMainWindowFactory != null)
            {
                desktop.MainWindow = DesktopMainWindowFactory(vm);
            }
            else if (ApplicationLifetime is ISingleViewApplicationLifetime singleView)
            {
                singleView.MainView = new MainView
                {
                    DataContext = vm
                };
            }
        }

        base.OnFrameworkInitializationCompleted();
    }
}
