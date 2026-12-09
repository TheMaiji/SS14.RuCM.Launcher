using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using Serilog;
using SS14.Launcher.ViewModels;
using SS14.Launcher.ViewModels.MainWindowTabs;

namespace SS14.Launcher.Views.MainWindowTabs;

public partial class ServerListTabView : UserControl
{
    public ServerListTabView()
    {
        InitializeComponent();
    }

    // Double-clicking a row joins the server, like in the mockup.
    private void RowDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is Visual source && source.FindAncestorOfType<Button>() != null)
            return;

        if (DataContext is ServerListTabViewModel { SelectedServer: { IsOnline: true } server })
            server.ConnectPressed();
    }

    private async void OpenReplayClicked(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is not Window { DataContext: MainWindowViewModel mainVm } window)
        {
            Log.Error("Visual root isn't the main window!");
            return;
        }

        var result = await window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Select replay or content bundle file",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("Replay or content bundle files")
                {
                    Patterns = ["*.zip"],
                    MimeTypes = ["application/zip"],
                    AppleUniformTypeIdentifiers = ["zip"]
                }
            ]
        });

        if (result.Count == 0) // Cancelled
            return;

        using var file = result[0];
        if (!mainVm.IsContentBundleDropValid(file))
            return;

        ConnectingViewModel.StartContentBundle(mainVm, file);
    }
}
