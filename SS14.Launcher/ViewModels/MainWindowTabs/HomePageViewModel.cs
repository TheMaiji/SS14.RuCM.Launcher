using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using Avalonia.Threading;
using System.Diagnostics.CodeAnalysis;
using Avalonia.Controls;
using Avalonia.VisualTree;
using DynamicData;
using DynamicData.Alias;
using Microsoft.Toolkit.Mvvm.ComponentModel;
using Splat;
using SS14.Launcher.Localization;
using SS14.Launcher.Models.Data;
using SS14.Launcher.Models.EngineManager;
using SS14.Launcher.Models.ServerStatus;
using SS14.Launcher.Utility;
using SS14.Launcher.Views;

namespace SS14.Launcher.ViewModels.MainWindowTabs;

public partial class HomePageViewModel : MainWindowTabViewModel
{
    public MainWindowViewModel MainWindowViewModel { get; }
    private readonly DataManager _cfg;
    private readonly ServerStatusCache _statusCache = new ServerStatusCache();
    private readonly ServerListCache _serverListCache;

    public HomePageViewModel(MainWindowViewModel mainWindowViewModel)
    {
        MainWindowViewModel = mainWindowViewModel;
        _cfg = Locator.Current.GetRequiredService<DataManager>();
        _serverListCache = Locator.Current.GetRequiredService<ServerListCache>();
        _serverListCache.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(ServerListCache.Status))
            {
                OnPropertyChanged(nameof(RefreshEnabled));
            }
        };

        _cfg.FavoriteServers
            .Connect()
            .Select(x => new ServerEntryViewModel(MainWindowViewModel, _statusCache.GetStatusFor(x.Address), x, _statusCache, _cfg) { ViewedInFavoritesPane = true })
            .OnItemAdded(a =>
            {
                if (IsSelected)
                {
                    _statusCache.InitialUpdateStatus(a.CacheData);
                }
            })
            // Removed favorites must not keep being refreshed (and queried) from the cache.
            .OnItemRemoved(a => _statusCache.Remove(a.CacheData.Address))
            .SortAndBind(out var favorites, Comparer<ServerEntryViewModel>.Create((a, b) => {
                var dc = a.Favorite!.RaiseTime.CompareTo(b.Favorite!.RaiseTime);
                if (dc != 0)
                {
                    return -dc;
                }
                return string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase);
            }))
            .Subscribe(_ =>
            {
                FavoritesEmpty = favorites.Count == 0;
            });

        Favorites = favorites;

        // RuCM card on top of the page: a fixed address when one is configured, otherwise the hub entry.
        if (!string.IsNullOrEmpty(ConfigConstants.RuCMServerAddress))
        {
            SetRuCM(_statusCache.GetStatusFor(ConfigConstants.RuCMServerAddress));
        }
        else
        {
            _serverListCache.AllServers.CollectionChanged += (_, _) => FindRuCMOnHub();
            FindRuCMOnHub();
        }

        // Round time is shown in minutes; a 30 second tick keeps it current without a per-second timer.
        DispatcherTimer.Run(() =>
        {
            if (IsSelected)
                OnPropertyChanged(nameof(RuCMStatusLine));
            return true;
        }, TimeSpan.FromSeconds(30));
    }

    // ===== RuCM card =====

    private ServerStatusData? _rucm;

    private void FindRuCMOnHub()
    {
        var match = _serverListCache.AllServers.FirstOrDefault(s =>
            s.Name?.Contains(ConfigConstants.RuCMServerNameMatch, StringComparison.OrdinalIgnoreCase) == true);

        if (match != null && !ReferenceEquals(match, _rucm))
            SetRuCM(match);
    }

    private void SetRuCM(ServerStatusData data)
    {
        if (_rucm != null)
            _rucm.PropertyChanged -= RuCMOnPropertyChanged;

        _rucm = data;
        _rucm.PropertyChanged += RuCMOnPropertyChanged;
        RuCMChanged();
    }

    private void RuCMOnPropertyChanged(object? sender, PropertyChangedEventArgs e) => RuCMChanged();

    private void RuCMChanged()
    {
        OnPropertyChanged(nameof(RuCMName));
        OnPropertyChanged(nameof(RuCMStatusLine));
        OnPropertyChanged(nameof(RuCMOnline));
        OnPropertyChanged(nameof(RuCMOffline));
    }

    public string RuCMName => string.IsNullOrWhiteSpace(_rucm?.Name)
        ? LocalizationManager.Instance.GetString("signal-home-rucm-fallback-name")
        : _rucm!.Name!;

    public bool RuCMOnline => _rucm?.Status == ServerStatusCode.Online;

    // Only an answered status check counts as offline; "not found yet" is shown as searching.
    public bool RuCMOffline => _rucm?.Status == ServerStatusCode.Offline;

    public string RuCMStatusLine
    {
        get
        {
            var loc = LocalizationManager.Instance;
            if (_rucm == null)
                return loc.GetString("signal-home-rucm-searching");

            switch (_rucm.Status)
            {
                case ServerStatusCode.Offline:
                    return loc.GetString("signal-home-rucm-offline");
                case ServerStatusCode.FetchingStatus:
                    return loc.GetString("server-entry-fetching");
            }

            var players = loc.GetString("signal-home-rucm-players",
                ("players", _rucm.PlayerCount), ("max", _rucm.SoftMaxPlayerCount));

            if (_rucm.RoundStatus == GameRoundStatus.InLobby)
                return $"{players} · {loc.GetString("server-entry-status-lobby")}";

            if (_rucm.RoundStartTime is { } start)
            {
                var ts = DateTime.UtcNow - start;
                if (ts < TimeSpan.Zero)
                    ts = TimeSpan.Zero;

                var time = loc.GetString("server-entry-round-time",
                    ("hours", Math.Floor(ts.TotalHours)), ("mins", ts.Minutes.ToString().PadLeft(2, '0')));
                return loc.GetString("signal-home-rucm-round", ("players", players), ("time", time));
            }

            return players;
        }
    }

    public void PlayPressed()
    {
        if (_rucm == null || !RuCMOnline)
            return;

        ConnectingViewModel.StartConnect(MainWindowViewModel, _rucm.Address);
    }

    public void OpenEngineSettings()
    {
        MainWindowViewModel.SelectTabOptions(OptionsTabViewModel.SectionEngine);
    }

    public string EngineChannelLabel => EngineChannelHelpers
        .FromCVar(_cfg.GetCVar(CVars.EngineChannel)) switch
        {
            EngineChannel.Stable => "STABLE",
            EngineChannel.Experimental => "EXPERIMENTAL",
            _ => "STANDARD",
        };

    public bool EngineChannelExperimental =>
        EngineChannelHelpers.FromCVar(_cfg.GetCVar(CVars.EngineChannel)) == EngineChannel.Experimental;

    public ReadOnlyObservableCollection<ServerEntryViewModel> Favorites { get; }

    [ObservableProperty] private bool _favoritesEmpty = true;

    public override string Name => LocalizationManager.Instance.GetString("tab-home-title");


    public override Avalonia.Media.Geometry Icon => TabIcons.Home;
    public Control? Control { get; set; }

    public bool RefreshEnabled => _serverListCache.Status != RefreshListStatus.UpdatingMaster;

    public async void DirectConnectPressed()
    {
        if (!TryGetWindow(out var window))
        {
            return;
        }

        var res = await new DirectConnectDialog().ShowDialog<string?>(window);
        if (res == null)
        {
            return;
        }

        ConnectingViewModel.StartConnect(MainWindowViewModel, res);
    }

    public async void AddFavoritePressed()
    {
        if (!TryGetWindow(out var window))
        {
            return;
        }

        var dialog = new AddFavoriteDialog(
            null,
            null,
            address => _cfg.FavoriteServers.Lookup(address).HasValue,
            editing: false);

        // Null if the dialog was closed without adding anything.
        if (await dialog.ShowDialog<(string name, string address)?>(window) is not { } result)
        {
            return;
        }

        try
        {
            // No name means the favorite shows the name the server reports.
            _cfg.AddFavoriteServer(new FavoriteServer(string.IsNullOrEmpty(result.name) ? null : result.name, result.address));
            _cfg.CommitConfig();
        }
        catch (ArgumentException)
        {
            // The dialog doesn't allow an address that is already a favorite, so this should not happen.
        }
    }

    private bool TryGetWindow([NotNullWhen(true)] out Window? window)
    {
        // The home page no longer hosts these dialogs' buttons, so use the main window directly.
        window = MainWindowViewModel.Control;
        return window != null;
    }

    /// <summary>Asks the status cache to query every favorite (used by the Servers page "Favorites" filter).</summary>
    public void UpdateFavoritesStatus()
    {
        foreach (var favorite in Favorites)
        {
            _statusCache.InitialUpdateStatus(favorite.CacheData);
        }
    }

    public void RefreshPressed()
    {
        if (!RefreshEnabled)
            return;

        _statusCache.Refresh();
        _serverListCache.RequestRefresh();
    }

    public override void Selected()
    {
        foreach (var favorite in Favorites)
        {
            _statusCache.InitialUpdateStatus(favorite.CacheData);
        }

        if (_rucm != null && !string.IsNullOrEmpty(ConfigConstants.RuCMServerAddress))
            _statusCache.InitialUpdateStatus(_rucm);

        _serverListCache.RequestInitialUpdate();

        OnPropertyChanged(nameof(EngineChannelLabel));
        OnPropertyChanged(nameof(EngineChannelExperimental));
        RuCMChanged();
    }
}
