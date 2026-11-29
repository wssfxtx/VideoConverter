using Avalonia.Controls;
using Avalonia.Input;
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
}
