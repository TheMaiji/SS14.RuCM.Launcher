using System;
using System.ComponentModel;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Serilog;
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
        LoadBackdrop();
    }

    // The source art is 4680×3310 and also carries a title on its right third.
    // Decode it at a reduced width off the UI thread (keeps memory low) and draw only the illustration part.
    // The file itself is shipped unmodified (CC-BY-NC-ND-4.0, see Assets/Backgrounds/attribution.yml).
    private const int BackdropDecodeWidth = 2400;
    private static readonly PixelRect BackdropCrop = new(0, 198, 1596, 1326);

    private async void LoadBackdrop()
    {
        try
        {
            // Decoding is the slow part and is thread-safe; the CroppedBitmap wrapper must live on the UI thread.
            var bitmap = await Task.Run(() =>
            {
                using var stream = AssetLoader.Open(new Uri("avares://SS14.Launcher/Assets/Backgrounds/Dropship.png"));
                return Bitmap.DecodeToWidth(stream, BackdropDecodeWidth, BitmapInterpolationMode.MediumQuality);
            });

            await Dispatcher.UIThread.InvokeAsync(() => Backdrop.Source = new CroppedBitmap(bitmap, BackdropCrop));
        }
        catch (Exception e)
        {
            // Decorative only: the launcher works the same without it.
            Log.Warning(e, "Failed to load backdrop image");
        }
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
