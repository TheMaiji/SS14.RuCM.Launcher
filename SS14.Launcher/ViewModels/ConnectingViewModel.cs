using System;
using System.Threading;
using Avalonia.Platform.Storage;
using Splat;
using SS14.Launcher.Localization;
using SS14.Launcher.Models;
using SS14.Launcher.Models.Data;
using SS14.Launcher.Utility;
using static SS14.Launcher.Models.Connector.ConnectionStatus;

namespace SS14.Launcher.ViewModels;

public class ConnectingViewModel : ViewModelBase
{
    private readonly Connector _connector;
    private readonly Updater _updater;
    private readonly MainWindowViewModel _windowVm;
    private readonly ConnectionType _connectionType;
    private readonly LocalizationManager _loc;

    private readonly CancellationTokenSource _cancelSource = new CancellationTokenSource();

    private readonly string? _givenReason;
    private readonly string _reasonSuffix;
    private string? _address;
    private bool _historyRecorded;

    public bool CanRetry => IsErrored && _address != null && _connector.Status != AuthenticationRequired;

    public bool IsErrored
        => _connector.Status is ConnectionFailed or AuthenticationRequired or UntrustedEnhancedEndpoint ||
           _connector.Status == UpdateError ||
           _connector.Status == NotAContentBundle ||
           _connector is { Status: ClientExited, ClientExitedBadly: true };

    public static event Action? StartedConnecting;

    public ConnectingViewModel(Connector connector, MainWindowViewModel windowVm, string? givenReason, ConnectionType connectionType)
    {
        _updater = Locator.Current.GetRequiredService<Updater>();
        _loc = LocalizationManager.Instance;
        _connector = connector;
        _windowVm = windowVm;
        _connectionType = connectionType;
        _givenReason = givenReason;
        _reasonSuffix = (givenReason != null) ? ("\n" + givenReason) : "";

        _updater.PropertyChanged += OnUpdaterChanged;
        _connector.PropertyChanged += (_, e) =>
        {
            switch (e.PropertyName)
            {
                case nameof(_connector.Status):
                    if (_connector.Status == ClientRunning)
                    {
                        _windowVm.ClientSessionChanged(true);
                        _connector.ClientSessionEnded += () => _windowVm.ClientSessionChanged(false);
                    }
                    RecordConnectionOutcome();
                    OnPropertyChanged(nameof(CanRetry));
                    OnPropertyChanged(nameof(ProgressIndeterminate));
                    OnPropertyChanged(nameof(StatusText));
                    OnPropertyChanged(nameof(ProgressBarVisible));
                    OnPropertyChanged(nameof(IsErrored));
                    OnPropertyChanged(nameof(IsAskingPrivacyPolicy));

                    if (_connector.Status == ClientRunning
                        || _connector.Status == Cancelled
                        || _connector is { Status: ClientExited, ClientExitedBadly: false })
                    {
                        CloseOverlay();
                    }

                    break;
                case nameof(_connector.PrivacyPolicyDifferentVersion):
                    OnPropertyChanged(nameof(PrivacyPolicyText));
                    break;
                case nameof(_connector.ClientExitedBadly):
                    OnPropertyChanged(nameof(StatusText));
                    OnPropertyChanged(nameof(IsErrored));
                    break;
            }
        };
    }

    private void OnUpdaterChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(_updater.Progress):
                OnPropertyChanged(nameof(Progress));
                OnPropertyChanged(nameof(ProgressIndeterminate));
                OnPropertyChanged(nameof(ProgressText));
                break;

            case nameof(_updater.Speed):
                OnPropertyChanged(nameof(SpeedText));
                OnPropertyChanged(nameof(SpeedIndeterminate));
                break;

            case nameof(_updater.Status):
                OnPropertyChanged(nameof(StatusText));
                break;
        }
    }

    private void RecordConnectionOutcome()
    {
        var outcome = _connector.Status switch
        {
            ClientRunning => "signal-history-launched",
            ConnectionFailed or UntrustedEnhancedEndpoint => "signal-history-connection-failed",
            AuthenticationRequired => "signal-auth-required",
            UpdateError => "signal-history-update-failed",
            ClientExited when _connector.ClientExitedBadly => "signal-history-launch-failed",
            Cancelled => "signal-history-cancelled",
            _ => null
        };
        if (_historyRecorded || _address == null || outcome == null)
            return;

        _historyRecorded = true;
        var cfg = _windowVm.Cfg;
        var history = cfg.GetCVar(CVars.SignalConnectionHistory);
        cfg.SetCVar(CVars.SignalConnectionHistory, ConnectionHistory.Append(history, _address, outcome, DateTimeOffset.UtcNow));
        cfg.CommitConfig();
    }

    public float Progress
    {
        get
        {
            if (_updater.Progress is not { total: > 0 })
            {
                return 0;
            }

            var (downloaded, total, _) = _updater.Progress.Value;

            return downloaded / (float)total;
        }
    }

    public string ProgressText
    {
        get
        {
            if (_updater.Progress is not { total: > 0 })
            {
                return "";
            }

            var (downloaded, total, unit) = _updater.Progress.Value;

            return unit switch
            {
                Updater.ProgressUnit.Bytes => $"{Helpers.FormatBytes(downloaded)} / {Helpers.FormatBytes(total)}",
                _ => $"{downloaded} / {total}"
            };
        }
    }

    public bool ProgressIndeterminate
        => _connector.Status != Updating
           || _updater.Progress is not { total: > 0 };

    public bool ProgressBarVisible
        => !IsErrored && _connector.Status is not (ClientExited or ClientRunning);

    public bool SpeedIndeterminate => _connector.Status != Updating || _updater.Speed == null;

    public string SpeedText
    {
        get
        {
            if (_updater.Speed is not { } speed)
                return "";

            return $"{Helpers.FormatBytes(speed)}/s";
        }
    }

    public string StatusText
        => _connector.Status switch
        {
            None => _loc.GetString("connecting-status-none") + _reasonSuffix,
            UpdateError => FormatUpdateError(),
            Updating => _loc.GetString("connecting-status-updating", ("status", _loc.GetString(_updater.Status switch
            {
                Updater.UpdateStatus.CheckingClientUpdate => "connecting-update-status-checking-client-update",
                Updater.UpdateStatus.DownloadingEngineVersion => "connecting-update-status-downloading-engine",
                Updater.UpdateStatus.PreparingRuCmEngine => "signal-preparing-rucm-engine",
                Updater.UpdateStatus.DownloadingClientUpdate => "connecting-update-status-downloading-content",
                Updater.UpdateStatus.FetchingClientManifest => "connecting-update-status-fetching-manifest",
                Updater.UpdateStatus.Verifying => "connecting-update-status-verifying",
                Updater.UpdateStatus.CullingEngine => "connecting-update-status-culling-engine",
                Updater.UpdateStatus.CullingContent => "connecting-update-status-culling-content",
                Updater.UpdateStatus.Ready => "connecting-update-status-ready",
                Updater.UpdateStatus.CheckingEngineModules => "connecting-update-status-checking-engine-modules",
                Updater.UpdateStatus.DownloadingEngineModules => "connecting-update-status-downloading-engine-modules",
                Updater.UpdateStatus.CommittingDownload => "connecting-update-status-committing-download",
                Updater.UpdateStatus.LoadingIntoDb => "connecting-update-status-loading-into-db",
                Updater.UpdateStatus.LoadingContentBundle => "connecting-update-status-loading-content-bundle",
                _ => "connecting-update-status-unknown"
            }))) + _reasonSuffix,
            Connecting => _loc.GetString("connecting-status-connecting") + _reasonSuffix,
            ConnectionFailed => _loc.GetString("connecting-status-connection-failed"),
            CheckingSession => _loc.GetString("signal-checking-session"),
            AuthenticationRequired => _loc.GetString("signal-auth-required"),
            CheckingCompatibility => _loc.GetString("signal-checking-compatibility"),
            UntrustedEnhancedEndpoint => _loc.GetString("signal-untrusted-enhanced-endpoint"),
            StartingClient => _loc.GetString("connecting-status-starting-client") + _reasonSuffix,
            NotAContentBundle => _loc.GetString("connecting-status-not-a-content-bundle"),
            ClientExited => _connector.ClientExitedBadly
                ? _loc.GetString("connecting-status-client-crashed")
                : "",
            _ => ""
        };

    private string FormatUpdateError()
    {
        return _updater.UpdateException switch
        {
            NoEngineForPlatformException => _loc.GetString("connecting-status-update-error-no-engine-for-platform"),
            NoModuleForPlatformException => _loc.GetString("connecting-status-update-error-no-module-for-platform"),
            _ => _loc.GetString("connecting-status-update-error",
                ("err", _updater.UpdateException?.Message ?? _loc.GetString("connecting-status-update-error-unknown")))
        };
    }

    public string TitleText => _connectionType switch
    {
        ConnectionType.Server => _loc.GetString("connecting-title-connecting"),
        ConnectionType.ContentBundle => _loc.GetString("connecting-title-content-bundle"),
        _ => ""
    };

    public bool IsAskingPrivacyPolicy => _connector.Status == AwaitingPrivacyPolicyAcceptance;

    public string PrivacyPolicyText => _connector.PrivacyPolicyDifferentVersion
        ? _loc.GetString("connecting-privacy-policy-text-version-changed")
        : _loc.GetString("connecting-privacy-policy-text");

    public static void StartConnect(MainWindowViewModel windowVm, string address, string? givenReason = null)
    {
        var connector = new Connector();
        var vm = new ConnectingViewModel(connector, windowVm, givenReason, ConnectionType.Server);
        windowVm.ConnectingVM = vm;
        vm.Start(address);
        StartedConnecting?.Invoke();
    }

    public static void StartContentBundle(MainWindowViewModel windowVm, IStorageFile file)
    {
        var connector = new Connector();
        var vm = new ConnectingViewModel(connector, windowVm, null, ConnectionType.ContentBundle);
        windowVm.ConnectingVM = vm;
        vm.StartContentBundle(file);
        StartedConnecting?.Invoke();
    }

    private void Start(string address)
    {
        _address = address;
        _connector.Connect(address, _cancelSource.Token);
    }

    private void StartContentBundle(IStorageFile file)
    {
        _connector.LaunchContentBundle(file, _cancelSource.Token);
    }

    public void Retry()
    {
        if (!CanRetry || _address is not { } address || _windowVm.ConnectingVM != this)
            return;

        CloseOverlay();
        StartConnect(_windowVm, address, _givenReason);
    }

    public void ErrorDismissed()
    {
        CloseOverlay();
    }

    private void CloseOverlay()
    {
        _updater.PropertyChanged -= OnUpdaterChanged;
        if (_windowVm.ConnectingVM == this)
            _windowVm.ConnectingVM = null;
    }

    public void Cancel()
    {
        _cancelSource.Cancel();
    }

    public void PrivacyPolicyView()
    {
        Helpers.SafeOpenServerUri(_connector.PrivacyPolicyInfo!.Link);
    }

    public void PrivacyPolicyAccept()
    {
        _connector.ConfirmPrivacyPolicy(PrivacyPolicyAcceptResult.Accepted);
    }

    public void PrivacyPolicyDeny()
    {
        _connector.ConfirmPrivacyPolicy(PrivacyPolicyAcceptResult.Denied);
    }

    public enum ConnectionType
    {
        Server,
        ContentBundle
    }
}
