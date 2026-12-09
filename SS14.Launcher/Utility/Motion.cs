using System;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Styling;

namespace SS14.Launcher.Utility;

/// <summary>
/// Turns the SIGNAL interface motion (Theme/ThemeMotion.xaml) on and off at runtime.
/// </summary>
public static class Motion
{
    private static StyleInclude? _include;

    public static bool Enabled { get; private set; }

    public static void Apply(bool enabled)
    {
        if (Application.Current is not { } app)
            return;

        _include ??= new StyleInclude(new Uri("avares://SS14.Launcher/"))
        {
            Source = new Uri("avares://SS14.Launcher/Theme/ThemeMotion.xaml")
        };

        if (enabled && !app.Styles.Contains(_include))
            app.Styles.Add(_include);
        else if (!enabled)
            app.Styles.Remove(_include);

        Enabled = enabled;
    }

    // Short rise and fade, used when content changes in place (detail card, pages).
    private static readonly Animation Enter = new()
    {
        Duration = TimeSpan.FromMilliseconds(280),
        Easing = new SplineEasing(0.2, 0.7, 0.2, 1),
        FillMode = FillMode.Both,
        Children =
        {
            new KeyFrame
            {
                Cue = new Cue(0),
                Setters = { new Setter(Visual.OpacityProperty, 0.0), new Setter(TranslateTransform.YProperty, 8.0) }
            },
            new KeyFrame
            {
                Cue = new Cue(1),
                Setters = { new Setter(Visual.OpacityProperty, 1.0), new Setter(TranslateTransform.YProperty, 0.0) }
            },
        }
    };

    public static void PlayEnter(Animatable target)
    {
        if (Enabled)
            Enter.RunAsync(target);
    }
}
