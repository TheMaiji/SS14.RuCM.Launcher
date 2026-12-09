using Avalonia.Media;

namespace SS14.Launcher.ViewModels.MainWindowTabs;

public abstract class MainWindowTabViewModel : ViewModelBase
{
    public abstract string Name { get; }

    /// <summary>
    /// Line icon drawn next to the tab name in the sidebar (24×24 box, stroked).
    /// </summary>
    public virtual Geometry? Icon => null;

    public bool IsSelected { get; set; }

    public virtual void Selected()
    {
    }
}

/// <summary>Sidebar icons, same shapes as the SIGNAL mockup.</summary>
public static class TabIcons
{
    public static readonly Geometry Home = Geometry.Parse("M4,11 L12,4 L20,11 L20,20 L15,20 L15,14 L9,14 L9,20 L4,20 Z");
    public static readonly Geometry Servers = Geometry.Parse("M5,6 L19,6 M5,12 L19,12 M5,18 L19,18");
    public static readonly Geometry Settings = Geometry.Parse(
        "M15,12 A3,3 0 1 1 9,12 A3,3 0 1 1 15,12 Z " +
        "M12,2.5 L12,5.5 M12,18.5 L12,21.5 M2.5,12 L5.5,12 M18.5,12 L21.5,12 " +
        "M5.3,5.3 L7.4,7.4 M16.6,16.6 L18.7,18.7 M5.3,18.7 L7.4,16.6 M16.6,7.4 L18.7,5.3");
    public static readonly Geometry Discord = Geometry.Parse("M4,5 L20,5 L20,16 L9,16 L4,20 Z");
    public static readonly Geometry Dev = Geometry.Parse("M8,8 L4,12 L8,16 M16,8 L20,12 L16,16");
}
