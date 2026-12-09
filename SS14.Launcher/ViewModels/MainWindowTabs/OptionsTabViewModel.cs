using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Splat;
using SS14.Launcher.Localization;
using SS14.Launcher.Models.ContentManagement;
using SS14.Launcher.Models.Data;
using SS14.Launcher.Models.EngineManager;
using Serilog;
using SS14.Launcher.Utility;

namespace SS14.Launcher.ViewModels.MainWindowTabs;

public class OptionsTabViewModel : MainWindowTabViewModel
{
    public DataManager Cfg { get; }
    private readonly IEngineManager _engineManager;
    private readonly ContentManager _contentManager;

    public LanguageSelectorViewModel Language { get; } = new();

    public OptionsTabViewModel()
    {
        Cfg = Locator.Current.GetRequiredService<DataManager>();
        _engineManager = Locator.Current.GetRequiredService<IEngineManager>();
        _contentManager = Locator.Current.GetRequiredService<ContentManager>();

        DisableIncompatibleMacOS = OperatingSystem.IsMacOS();
    }
    public bool DisableIncompatibleMacOS { get; }

    public override string Name => LocalizationManager.Instance.GetString("tab-options-title");


    public override Avalonia.Media.Geometry Icon => TabIcons.Settings;

    // ===== Sections =====

    public const string SectionAccount = "account";
    public const string SectionEngine = "engine";
    public const string SectionHubs = "hubs";
    public const string SectionInterface = "interface";
    public const string SectionDiagnostics = "diagnostics";

    private static readonly string[] Sections =
        [SectionAccount, SectionEngine, SectionHubs, SectionInterface, SectionDiagnostics];

    public string[] SectionNames { get; } =
    [
        LocalizationManager.Instance.GetString("signal-options-section-account"),
        LocalizationManager.Instance.GetString("signal-options-section-engine"),
        LocalizationManager.Instance.GetString("signal-options-section-hubs"),
        LocalizationManager.Instance.GetString("signal-options-section-interface"),
        LocalizationManager.Instance.GetString("signal-options-section-diagnostics"),
    ];

    private int _sectionIndex;

    public int SectionIndex
    {
        get => _sectionIndex;
        set
        {
            if (value < 0 || value >= Sections.Length || value == _sectionIndex)
                return;

            _sectionIndex = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Section));
            OnPropertyChanged(nameof(IsAccount));
            OnPropertyChanged(nameof(IsEngine));
            OnPropertyChanged(nameof(IsHubs));
            OnPropertyChanged(nameof(IsInterface));
            OnPropertyChanged(nameof(IsDiagnostics));
        }
    }

    public string Section
    {
        get => Sections[_sectionIndex];
        set => SectionIndex = Array.IndexOf(Sections, value);
    }

    public bool IsAccount => Section == SectionAccount;
    public bool IsEngine => Section == SectionEngine;
    public bool IsHubs => Section == SectionHubs;
    public bool IsInterface => Section == SectionInterface;
    public bool IsDiagnostics => Section == SectionDiagnostics;

    // ===== Engine channel =====

    public EngineChannel EngineChannel
    {
        get => EngineChannelHelpers.FromCVar(Cfg.GetCVar(CVars.EngineChannel));
        set
        {
            if (value == EngineChannel)
                return;

            Log.Information("Switching engine channel from {Old} to {New}", EngineChannel, value);
            Cfg.SetCVar(CVars.EngineChannel, (int)value);
            Cfg.CommitConfig();

            // Engine versions are stored by version number only, so builds of the old channel
            // would be reused for the new one. Drop them; the right ones download on the next connect.
            _engineManager.ClearAllEngines();
            EngineChannelSwitched = true;

            OnPropertyChanged();
            OnPropertyChanged(nameof(EngineStandard));
            OnPropertyChanged(nameof(EngineStable));
            OnPropertyChanged(nameof(EngineExperimental));
            OnPropertyChanged(nameof(EngineChannelSwitched));
        }
    }

    public bool EngineStandard
    {
        get => EngineChannel == EngineChannel.Standard;
        set { if (value) EngineChannel = EngineChannel.Standard; }
    }

    public bool EngineStable
    {
        get => EngineChannel == EngineChannel.Stable;
        set { if (value) EngineChannel = EngineChannel.Stable; }
    }

    public bool EngineExperimental
    {
        get => EngineChannel == EngineChannel.Experimental;
        set { if (value) EngineChannel = EngineChannel.Experimental; }
    }

    public bool EngineStableUnavailable => !EngineChannel.Stable.IsAvailable();
    public bool EngineExperimentalUnavailable => !EngineChannel.Experimental.IsAvailable();

    public bool EngineChannelSwitched { get; private set; }

    // ===== Interface =====

    public bool Animations
    {
        get => Cfg.GetCVar(CVars.Animations);
        set
        {
            Cfg.SetCVar(CVars.Animations, value);
            Motion.Apply(value);
            Cfg.CommitConfig();
            OnPropertyChanged();
        }
    }

    public string LauncherVersionText => $"SIGNAL v{LauncherVersion.Version}";

    public bool CompatMode
    {
        get => Cfg.GetCVar(CVars.CompatMode);
        set
        {
            Cfg.SetCVar(CVars.CompatMode, value);
            Cfg.CommitConfig();
        }
    }

    public bool LogLauncherVerbose
    {
        get => Cfg.GetCVar(CVars.LogLauncherVerbose);
        set
        {
            Cfg.SetCVar(CVars.LogLauncherVerbose, value);
            Cfg.CommitConfig();
        }
    }

    public bool PrefetchFavoriteServers
    {
        get => Cfg.GetCVar(CVars.PrefetchFavoriteServers);
        set
        {
            Cfg.SetCVar(CVars.PrefetchFavoriteServers, value);
            Cfg.CommitConfig();
            OnPropertyChanged();
        }
    }

    public bool OverrideAssets
    {
        get => Cfg.GetCVar(CVars.OverrideAssets);
        set
        {
            Cfg.SetCVar(CVars.OverrideAssets, value);
            Cfg.CommitConfig();
        }
    }

    public void ClearEngines()
    {
        _engineManager.ClearAllEngines();
    }

    public async Task<bool> ClearServerContent()
    {
        return await _contentManager.ClearAll();
    }

    public void OpenLogDirectory()
    {
        Process.Start(new ProcessStartInfo
        {
            UseShellExecute = true,
            FileName = LauncherPaths.DirLogs
        });
    }

    public void OpenAccountSettings()
    {
        Helpers.OpenUri(ConfigConstants.AccountManagementUrl);
    }
}
