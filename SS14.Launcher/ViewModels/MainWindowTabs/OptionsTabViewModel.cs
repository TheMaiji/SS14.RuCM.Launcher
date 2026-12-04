using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Splat;
using SS14.Launcher.Localization;
using SS14.Launcher.Models.ContentManagement;
using SS14.Launcher.Models.Data;
using SS14.Launcher.Models.EngineManager;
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

    public int RuCmEngineMode
    {
        get => Cfg.GetCVar(CVars.RuCmEngineMode);
        set
        {
            if (value is < RuCmEngineSelection.Stable or > RuCmEngineSelection.Standard || value == RuCmEngineMode)
                return;

            Cfg.SetCVar(CVars.RuCmEngineMode, value);
            OnPropertyChanged(nameof(RuCmEngineMode));
            OnPropertyChanged(nameof(IsStandardEngine));
            OnPropertyChanged(nameof(IsStableEngine));
            OnPropertyChanged(nameof(IsExperimentalEngine));
            Cfg.CommitConfig();
        }
    }

    public bool IsStandardEngine
    {
        get => RuCmEngineMode == RuCmEngineSelection.Standard;
        set { if (value) RuCmEngineMode = RuCmEngineSelection.Standard; }
    }

    public bool IsStableEngine
    {
        get => RuCmEngineMode == RuCmEngineSelection.Stable;
        set { if (value) RuCmEngineMode = RuCmEngineSelection.Stable; }
    }

    public bool IsExperimentalEngine
    {
        get => RuCmEngineMode == RuCmEngineSelection.Experimental;
        set { if (value) RuCmEngineMode = RuCmEngineSelection.Experimental; }
    }

    public int SignalEffects
    {
        get => Math.Clamp(Cfg.GetCVar(CVars.SignalEffects), 0, 2);
        set
        {
            if (value is < 0 or > 2 || value == SignalEffects)
                return;

            Cfg.SetCVar(CVars.SignalEffects, value);
            Cfg.CommitConfig();
            OnPropertyChanged();
        }
    }

    public bool SignalAudio
    {
        get => Cfg.GetCVar(CVars.SignalAudio);
        set
        {
            if (value == SignalAudio)
                return;

            Cfg.SetCVar(CVars.SignalAudio, value);
            Cfg.CommitConfig();
            OnPropertyChanged();
        }
    }

    public bool SignalAudioAvailable => OperatingSystem.IsWindows();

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
