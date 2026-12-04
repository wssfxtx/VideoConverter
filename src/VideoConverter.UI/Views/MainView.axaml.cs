using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using VideoConverter.ViewModels;

namespace VideoConverter.Views;

public partial class MainView : UserControl
{
    private double _lastLayoutWidth = -1;
    private double _lastLayoutHeight = -1;
    private MainViewModel? _subscribedVm;

    public MainView()
    {
        InitializeComponent();
        SizeChanged += OnMainViewSizeChanged;
        LayoutUpdated += OnMainViewLayoutUpdated;
        DataContextChanged += OnMainViewDataContextChanged;
    }

    private void OnMainViewDataContextChanged(object? sender, EventArgs e)
    {
        if (_subscribedVm != null)
        {
            _subscribedVm.ActiveProcessingTaskChanged -= OnActiveProcessingTaskChanged;
            _subscribedVm = null;
        }

        if (DataContext is MainViewModel vm)
        {
            _subscribedVm = vm;
            vm.ActiveProcessingTaskChanged += OnActiveProcessingTaskChanged;
        }
    }

    private void OnActiveProcessingTaskChanged(TaskItemViewModel task)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (TaskQueueListBox.IsVisible)
            {
                TaskQueueListBox.ScrollIntoView(task);
            }
        }, DispatcherPriority.Background);
    }

    private void OnMainViewSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        ApplyResponsiveLayout(e.NewSize.Width, e.NewSize.Height);
    }

    private void OnMainViewLayoutUpdated(object? sender, EventArgs e)
    {
        if (Bounds.Width > 0 && Bounds.Height > 0)
        {
            UpdateQueueHostHeight(Bounds.Width, Bounds.Height);
        }
    }

    private void ApplyResponsiveLayout(double width, double height)
    {
        if (width <= 0 || height <= 0) return;

        bool widthTierChanged =
            (_lastLayoutWidth < 0) ||
            (_lastLayoutWidth >= 1060) != (width >= 1060) ||
            (_lastLayoutWidth >= 960) != (width >= 960) ||
            (_lastLayoutWidth >= 820) != (width >= 820) ||
            (_lastLayoutWidth >= 720) != (width >= 720) ||
            (_lastLayoutWidth >= 680) != (width >= 680) ||
            (_lastLayoutWidth >= 520) != (width >= 520);

        if (widthTierChanged)
        {
            // 1. TitleBar responsiveness
            TitlePlatformBadge.IsVisible = width >= 920;
            TitleHudBorder.IsVisible = width >= 720;
            TitleBrandText.FontSize = width < 520 ? 11 : 13;
            TitleServerText.MaxWidth = width < 520 ? 88 : 130;

            // Compact outer margins for mainstream phones (360px - 430px)
            double sidePad = width < 520 ? 8 : 16;
            ConfigDeckBorder.Margin = new Thickness(sidePad, width < 520 ? 8 : 12, sidePad, 0);
            ToolbarBorder.Margin = new Thickness(sidePad, width < 520 ? 8 : 10, sidePad, 0);
            QueueHostGrid.Margin = new Thickness(sidePad, width < 520 ? 8 : 10, sidePad, 0);
            BottomDockBorder.Margin = new Thickness(sidePad, width < 520 ? 8 : 10, sidePad, width < 520 ? 8 : 12);

            // Responsive modal overlay padding & 2-column stacking on mobile
            double modalPad = width < 680 ? 10 : (width < 960 ? 20 : 40);
            ServerBrowserOverlay.Padding = new Thickness(modalPad);
            SambaBrowserOverlay.Padding = new Thickness(width < 680 ? 10 : 28);
            LogViewerOverlay.Padding = new Thickness(modalPad);
            ClearAllConfirmOverlay.Padding = new Thickness(width < 680 ? 12 : 24);
            ServerManagerOverlay.Padding = new Thickness(width < 680 ? 10 : 24);

            if (width >= 720)
            {
                SambaBodyGrid.ColumnDefinitions = new ColumnDefinitions("290,*");
                SambaBodyGrid.RowDefinitions = new RowDefinitions("*");
                Grid.SetColumn(SambaSidebarBorder, 0);
                Grid.SetRow(SambaSidebarBorder, 0);
                SambaSidebarBorder.Margin = new Thickness(0, 0, 12, 0);
                SambaSidebarBorder.MaxHeight = double.PositiveInfinity;
                Grid.SetColumn(SambaRightPanelGrid, 1);
                Grid.SetRow(SambaRightPanelGrid, 0);

                ServerManagerBodyGrid.ColumnDefinitions = new ColumnDefinitions("*,1.1*");
                ServerManagerBodyGrid.RowDefinitions = new RowDefinitions("Auto");
                Grid.SetColumn(ServerListCardBorder, 0);
                Grid.SetRow(ServerListCardBorder, 0);
                Grid.SetColumn(ServerFormCardBorder, 1);
                Grid.SetRow(ServerFormCardBorder, 0);
            }
            else
            {
                SambaBodyGrid.ColumnDefinitions = new ColumnDefinitions("*");
                SambaBodyGrid.RowDefinitions = new RowDefinitions("Auto,*");
                Grid.SetColumn(SambaSidebarBorder, 0);
                Grid.SetRow(SambaSidebarBorder, 0);
                SambaSidebarBorder.Margin = new Thickness(0, 0, 0, 10);
                SambaSidebarBorder.MaxHeight = 170;
                Grid.SetColumn(SambaRightPanelGrid, 0);
                Grid.SetRow(SambaRightPanelGrid, 1);

                ServerManagerBodyGrid.ColumnDefinitions = new ColumnDefinitions("*");
                ServerManagerBodyGrid.RowDefinitions = new RowDefinitions("Auto,Auto");
                Grid.SetColumn(ServerListCardBorder, 0);
                Grid.SetRow(ServerListCardBorder, 0);
                Grid.SetColumn(ServerFormCardBorder, 0);
                Grid.SetRow(ServerFormCardBorder, 1);
            }

            // 2. Configuration Deck cards: 4x1 (>=1060), 2x2 (680..1059), 1x4 (<680 mobile)
            ConfigDeckGrid.RowDefinitions.Clear();
            ConfigDeckGrid.ColumnDefinitions.Clear();

            if (width >= 1060)
            {
                ConfigDeckGrid.ColumnDefinitions = new ColumnDefinitions("*,*,*,*");
                ConfigDeckGrid.RowDefinitions = new RowDefinitions("Auto");
                SetCardPlacement(Card1Border, 0, 0, new Thickness(0, 0, 6, 0));
                SetCardPlacement(Card2Border, 1, 0, new Thickness(6, 0, 6, 0));
                SetCardPlacement(Card3Border, 2, 0, new Thickness(6, 0, 6, 0));
                SetCardPlacement(Card4Border, 3, 0, new Thickness(6, 0, 0, 0));
            }
            else if (width >= 680)
            {
                ConfigDeckGrid.ColumnDefinitions = new ColumnDefinitions("*,*");
                ConfigDeckGrid.RowDefinitions = new RowDefinitions("Auto,Auto");
                SetCardPlacement(Card1Border, 0, 0, new Thickness(0, 0, 6, 6));
                SetCardPlacement(Card2Border, 1, 0, new Thickness(6, 0, 0, 6));
                SetCardPlacement(Card3Border, 0, 1, new Thickness(0, 6, 6, 0));
                SetCardPlacement(Card4Border, 1, 1, new Thickness(6, 6, 0, 0));
            }
            else
            {
                ConfigDeckGrid.ColumnDefinitions = new ColumnDefinitions("*");
                ConfigDeckGrid.RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto");
                SetCardPlacement(Card1Border, 0, 0, new Thickness(0, 0, 0, 6));
                SetCardPlacement(Card2Border, 0, 1, new Thickness(0, 0, 0, 6));
                SetCardPlacement(Card3Border, 0, 2, new Thickness(0, 0, 0, 6));
                SetCardPlacement(Card4Border, 0, 3, new Thickness(0));
            }

            // 3. Action Toolbar stacking on <960px
            if (width >= 960)
            {
                ToolbarRow0Grid.ColumnDefinitions = new ColumnDefinitions("*,Auto");
                ToolbarRow0Grid.RowDefinitions = new RowDefinitions("Auto");
                ToolbarRow0Grid.RowSpacing = 0;
                Grid.SetColumn(ToolbarImportPanel, 0);
                Grid.SetRow(ToolbarImportPanel, 0);
                ToolbarImportPanel.Margin = new Thickness(0, 0, 12, 0);
                Grid.SetColumn(ToolbarActionsPanel, 1);
                Grid.SetRow(ToolbarActionsPanel, 0);
                ToolbarActionsPanel.HorizontalAlignment = HorizontalAlignment.Right;

                ToolbarRow1Grid.ColumnDefinitions = new ColumnDefinitions("*,Auto");
                ToolbarRow1Grid.RowDefinitions = new RowDefinitions("Auto");
                ToolbarRow1Grid.RowSpacing = 0;
                Grid.SetColumn(ToolbarOutputGrid, 0);
                Grid.SetRow(ToolbarOutputGrid, 0);
                ToolbarOutputGrid.Margin = new Thickness(0, 0, 16, 0);
                Grid.SetColumn(ToolbarOptionsPanel, 1);
                Grid.SetRow(ToolbarOptionsPanel, 0);
            }
            else
            {
                ToolbarRow0Grid.ColumnDefinitions = new ColumnDefinitions("*");
                ToolbarRow0Grid.RowDefinitions = new RowDefinitions("Auto,Auto");
                ToolbarRow0Grid.RowSpacing = 8;
                Grid.SetColumn(ToolbarImportPanel, 0);
                Grid.SetRow(ToolbarImportPanel, 0);
                ToolbarImportPanel.Margin = new Thickness(0);
                Grid.SetColumn(ToolbarActionsPanel, 0);
                Grid.SetRow(ToolbarActionsPanel, 1);
                ToolbarActionsPanel.HorizontalAlignment = HorizontalAlignment.Left;

                ToolbarRow1Grid.ColumnDefinitions = new ColumnDefinitions("*");
                ToolbarRow1Grid.RowDefinitions = new RowDefinitions("Auto,Auto");
                ToolbarRow1Grid.RowSpacing = 8;
                Grid.SetColumn(ToolbarOutputGrid, 0);
                Grid.SetRow(ToolbarOutputGrid, 0);
                ToolbarOutputGrid.Margin = new Thickness(0);
                Grid.SetColumn(ToolbarOptionsPanel, 0);
                Grid.SetRow(ToolbarOptionsPanel, 1);
            }

            // 4. Queue top bar stacking on <820px
            if (width >= 820)
            {
                QueueTopBarGrid.ColumnDefinitions = new ColumnDefinitions("*,Auto");
                QueueTopBarGrid.RowDefinitions = new RowDefinitions("Auto");
                QueueTopBarGrid.RowSpacing = 0;
                Grid.SetColumn(QueueSortHintPanel, 0);
                Grid.SetRow(QueueSortHintPanel, 0);
                Grid.SetColumn(QueueSelectionPanel, 1);
                Grid.SetRow(QueueSelectionPanel, 0);
            }
            else
            {
                QueueTopBarGrid.ColumnDefinitions = new ColumnDefinitions("*");
                QueueTopBarGrid.RowDefinitions = new RowDefinitions("Auto,Auto");
                QueueTopBarGrid.RowSpacing = 6;
                Grid.SetColumn(QueueSortHintPanel, 0);
                Grid.SetRow(QueueSortHintPanel, 0);
                Grid.SetColumn(QueueSelectionPanel, 0);
                Grid.SetRow(QueueSelectionPanel, 1);
            }

            // 5. Bottom status dock stacking on <960px
            if (width >= 960)
            {
                BottomDockGrid.ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto");
                BottomDockGrid.RowDefinitions = new RowDefinitions("Auto");
                BottomDockGrid.RowSpacing = 0;
                Grid.SetColumn(BottomFfmpegPanel, 0);
                Grid.SetRow(BottomFfmpegPanel, 0);
                Grid.SetColumn(BottomStatusSummaryText, 1);
                Grid.SetRow(BottomStatusSummaryText, 0);
                BottomStatusSummaryText.HorizontalAlignment = HorizontalAlignment.Center;
                BottomStatusSummaryText.Margin = new Thickness(12, 0);
                Grid.SetColumn(BottomSpeedProgressPanel, 2);
                Grid.SetRow(BottomSpeedProgressPanel, 0);
            }
            else
            {
                BottomDockGrid.ColumnDefinitions = new ColumnDefinitions("*");
                BottomDockGrid.RowDefinitions = new RowDefinitions("Auto,Auto,Auto");
                BottomDockGrid.RowSpacing = 6;
                Grid.SetColumn(BottomFfmpegPanel, 0);
                Grid.SetRow(BottomFfmpegPanel, 0);
                Grid.SetColumn(BottomStatusSummaryText, 0);
                Grid.SetRow(BottomStatusSummaryText, 1);
                BottomStatusSummaryText.HorizontalAlignment = HorizontalAlignment.Left;
                BottomStatusSummaryText.Margin = new Thickness(0);
                Grid.SetColumn(BottomSpeedProgressPanel, 0);
                Grid.SetRow(BottomSpeedProgressPanel, 2);
            }
        }

        _lastLayoutWidth = width;
        _lastLayoutHeight = height;
        UpdateQueueHostHeight(width, height);
    }

    private void UpdateQueueHostHeight(double width, double height)
    {
        double nonQueueHeight =
            TitleBarGrid.Bounds.Height +
            (UpdateBannerBorder.IsVisible ? UpdateBannerBorder.Bounds.Height : 0) +
            ProgressBannerStack.Bounds.Height +
            ConfigDeckBorder.Bounds.Height +
            ToolbarBorder.Bounds.Height +
            BottomDockBorder.Bounds.Height;

        if (nonQueueHeight < 80)
        {
            nonQueueHeight = width < 680 ? 640 : (width < 1060 ? 480 : 340);
        }

        double remaining = height - nonQueueHeight - 4;
        double minListHeight = width < 680 ? 420 : 380;
        double targetHeight = remaining >= minListHeight ? remaining : minListHeight;

        if (double.IsNaN(QueueHostGrid.Height) || Math.Abs(QueueHostGrid.Height - targetHeight) > 2.0)
        {
            QueueHostGrid.Height = targetHeight;
        }
    }

    private static void SetCardPlacement(Control card, int column, int row, Thickness margin)
    {
        Grid.SetColumn(card, column);
        Grid.SetRow(card, row);
        card.Margin = margin;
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
