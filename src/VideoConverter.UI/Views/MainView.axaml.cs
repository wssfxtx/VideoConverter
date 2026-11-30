using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using VideoConverter.ViewModels;

namespace VideoConverter.Views;

public partial class MainView : UserControl
{
    public MainView()
    {
        InitializeComponent();
    }

    private void TitleBar_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed &&
            TopLevel.GetTopLevel(this) is Window win)
        {
            win.BeginMoveDrag(e);
        }
    }

    private void TitleBar_DoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is MainViewModel vm && vm.Capabilities.SupportsWindowChrome)
        {
            vm.ToggleMaximizeWindow();
        }
    }

    private async void BrowserEntry_DoubleTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is Control src && (src is CheckBox || src.FindAncestorOfType<CheckBox>() != null))
        {
            return;
        }

        if (sender is not Control ctrl || DataContext is not MainViewModel vm)
        {
            return;
        }

        if (ctrl.DataContext is ServerBrowserEntryViewModel serverEntry && serverEntry.IsDirectory)
        {
            await vm.OpenServerEntryAsync(serverEntry);
        }
        else if (ctrl.DataContext is SambaBrowserEntryViewModel sambaEntry && (sambaEntry.IsDirectory || sambaEntry.IsShare))
        {
            await vm.OpenSambaEntryAsync(sambaEntry);
        }
    }
}
