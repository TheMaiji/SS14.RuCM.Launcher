using System;
using System.ComponentModel;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Styling;
using Splat;
using SS14.Launcher.Models.Data;
using SS14.Launcher.Utility;
using SS14.Launcher.ViewModels;

namespace SS14.Launcher.Views;

public sealed partial class MainWindowContent : UserControl
{
    // Short fade when switching pages. Opacity only, so it stays cheap.
    private static readonly Animation PageFade = new()
    {
        Duration = TimeSpan.FromMilliseconds(180),
        Easing = new CubicEaseOut(),
        Children =
        {
            new KeyFrame { Cue = new Cue(0), Setters = { new Setter(OpacityProperty, 0.0) } },
            new KeyFrame { Cue = new Cue(1), Setters = { new Setter(OpacityProperty, 1.0) } },
        }
    };

    private MainWindowViewModel? _viewModel;

    public MainWindowContent()
    {
        InitializeComponent();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        if (_viewModel != null)
            _viewModel.PropertyChanged -= ViewModelOnPropertyChanged;

        _viewModel = DataContext as MainWindowViewModel;

        if (_viewModel != null)
            _viewModel.PropertyChanged += ViewModelOnPropertyChanged;

        base.OnDataContextChanged(e);
    }

    private void ViewModelOnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(MainWindowViewModel.SelectedTab))
            return;

        var cfg = Locator.Current.GetRequiredService<DataManager>();
        if (cfg.GetCVar(CVars.Animations))
            PageFade.RunAsync(PageHost);
    }
}
