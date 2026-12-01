using System;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using VideoConverter.ViewModels;

namespace VideoConverter.Desktop;

public partial class MainWindow : Window, IWindowController
{
    public MainWindow()
    {
        InitializeComponent();
        AddHandler(DragDrop.DropEvent, OnDrop);
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        PropertyChanged += (_, e) =>
        {
            if (e.Property == WindowStateProperty || e.Property == OffScreenMarginProperty)
            {
                Padding = WindowState == WindowState.Maximized ? OffScreenMargin : default;
            }
        };
    }

    public MainWindow(MainViewModel viewModel) : this()
    {
        viewModel.WindowController = this;
        DataContext = viewModel;
    }

    public void Minimize() => WindowState = WindowState.Minimized;

    public void ToggleMaximize() =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private static void OnDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = DragDropEffects.Copy;
    }

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;

        var files = e.DataTransfer.TryGetFiles();
        if (files != null)
        {
            var paths = files.Select(f => f.Path.LocalPath)
                             .Where(p => !string.IsNullOrEmpty(p))
                             .ToList();
            if (paths.Count > 0)
            {
                await vm.AddVideoFilesAsync(paths);
            }
        }
    }
}
