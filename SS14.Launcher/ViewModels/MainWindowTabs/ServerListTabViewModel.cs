using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using Avalonia.Threading;
using Microsoft.Toolkit.Mvvm.ComponentModel;
using Splat;
using SS14.Launcher.Localization;
using SS14.Launcher.Models.Data;
using SS14.Launcher.Models.ServerStatus;
using SS14.Launcher.Utility;

namespace SS14.Launcher.ViewModels.MainWindowTabs;

public partial class ServerListTabViewModel : MainWindowTabViewModel
{
    private readonly LocalizationManager _loc = LocalizationManager.Instance;
    private readonly MainWindowViewModel _windowVm;
    private readonly ServerListCache _serverListCache;

    public ObservableList<ServerEntryViewModel> SearchedServers { get; } = [];
    private readonly Dictionary<string, ServerEntryViewModel> _serverViewModels = new();

    private string? _searchString;
    private readonly DispatcherTimer _searchThrottle = new() { Interval = TimeSpan.FromMilliseconds(200) };

    public override string Name => _loc.GetString("tab-servers-title");


    public override Avalonia.Media.Geometry Icon => TabIcons.Servers;

    public string? SearchString
    {
        get => _searchString;
        set
        {
            if (_searchString == value)
                return;

            OnPropertyChanging();
            _searchString = value;
            OnPropertyChanged();

            // Search string was changed, stop a potential old throttle timer and restart it
            _searchThrottle.Stop();
            _searchThrottle.Start();
        }
    }

    // ===== SIGNAL: list mode, sort and selection =====

    public const int ModeAll = 0;
    public const int ModeFavorites = 1;
    public const int ModeRecent = 2;

    public string[] ModeNames { get; } =
    [
        LocalizationManager.Instance.GetString("signal-servers-mode-all"),
        LocalizationManager.Instance.GetString("signal-servers-mode-favorites"),
        LocalizationManager.Instance.GetString("signal-servers-mode-recent"),
    ];

    private int _modeIndex;

    public int ModeIndex
    {
        get => _modeIndex;
        set
        {
            if (value is < 0 or > ModeRecent || value == _modeIndex)
                return;

            _modeIndex = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsModeAll));
            OnPropertyChanged(nameof(IsModeFavorites));
            OnPropertyChanged(nameof(SpinnerVisible));
            if (value == ModeFavorites)
                _windowVm.HomeTab.UpdateFavoritesStatus();
            if (value == ModeRecent)
                UpdateRecentStatus();
            UpdateSearchedList();
        }
    }

    public bool IsModeAll => _modeIndex == ModeAll;
    public bool IsModeFavorites => _modeIndex == ModeFavorites;

    public string[] SortNames { get; } =
    [
        LocalizationManager.Instance.GetString("signal-servers-sort-players"),
        LocalizationManager.Instance.GetString("signal-servers-sort-name"),
    ];

    private int _sortIndex;

    public int SortIndex
    {
        get => _sortIndex;
        set
        {
            if (value is < 0 or > 1 || value == _sortIndex)
                return;

            _sortIndex = value;
            OnPropertyChanged();
            UpdateSearchedList();
        }
    }

    private ServerEntryViewModel? _selectedServer;

    /// <summary>Server shown in the detail card. Selecting it fetches its description and links.</summary>
    public ServerEntryViewModel? SelectedServer
    {
        get => _selectedServer;
        set
        {
            if (ReferenceEquals(value, _selectedServer))
                return;

            if (_selectedServer != null)
                _selectedServer.IsExpanded = false;

            _selectedServer = value;

            if (_selectedServer != null)
                _selectedServer.IsExpanded = true;

            OnPropertyChanged();
            OnPropertyChanged(nameof(HasSelection));
        }
    }

    public bool HasSelection => _selectedServer != null;

    // Recently joined servers get their own status cache; they may not be on any hub.
    private readonly ServerStatusCache _recentCache = new();
    private readonly Dictionary<string, ServerEntryViewModel> _recentViewModels = new();
    private bool _favoritesHooked;

    private void UpdateRecentStatus()
    {
        foreach (var address in RecentServerHistory.Get(_windowVm.Cfg))
        {
            _recentCache.InitialUpdateStatus(_recentCache.GetStatusFor(address));
        }
    }

    public async void DirectConnectPressed() => _windowVm.HomeTab.DirectConnectPressed();
    public void AddFavoritePressed() => _windowVm.HomeTab.AddFavoritePressed();

    public bool SpinnerVisible => _modeIndex == ModeAll && _serverListCache.Status < RefreshListStatus.Updated;

    public bool RefreshEnabled => _serverListCache.Status != RefreshListStatus.UpdatingMaster;

    public string ListText
    {
        get
        {
            var status = _serverListCache.Status;
            switch (status)
            {
                case RefreshListStatus.Error:
                    return _loc.GetString("tab-servers-list-status-error");
                case RefreshListStatus.PartialError:
                    return _loc.GetString("tab-servers-list-status-partial-error");
                case RefreshListStatus.UpdatingMaster:
                    return _loc.GetString("tab-servers-list-status-updating-master");
                case RefreshListStatus.NotUpdated:
                    return "";
                case RefreshListStatus.Updated:
                default:
                    if (SearchedServers.Count == 0 && _serverListCache.AllServers.Count != 0)
                        return _loc.GetString("tab-servers-list-status-none-filtered");

                    if (_serverListCache.AllServers.Count == 0)
                        return _loc.GetString("tab-servers-list-status-none");

                    return "";
            }
        }
    }

    [ObservableProperty] private bool _filtersVisible;

    public ServerListFiltersViewModel Filters { get; }

    public ServerListTabViewModel(MainWindowViewModel windowVm)
    {
        Filters = new ServerListFiltersViewModel(windowVm.Cfg, _loc);
        Filters.FiltersUpdated += FiltersOnFiltersUpdated;

        _windowVm = windowVm;
        _serverListCache = Locator.Current.GetRequiredService<ServerListCache>();

        _serverListCache.AllServers.CollectionChanged += ServerListUpdated;

        _serverListCache.PropertyChanged += (_, args) =>
        {
            switch (args.PropertyName)
            {
                case nameof(ServerListCache.Status):
                    OnPropertyChanged(nameof(ListText));
                    OnPropertyChanged(nameof(SpinnerVisible));
                    OnPropertyChanged(nameof(RefreshEnabled));
                    break;
            }
        };

        _searchThrottle.Tick += (_, _) =>
        {
            // Interval since last search string change has passed, stop the timer and update the list
            _searchThrottle.Stop();
            UpdateSearchedList();
        };

        _loc.LanguageSwitched += () => Filters.UpdatePresentFilters(_serverListCache.AllServers);
    }

    private void FiltersOnFiltersUpdated()
    {
        UpdateSearchedList();
    }

    public override void Selected()
    {
        _serverListCache.RequestInitialUpdate();

        // Home tab is created after this one, so hook its favorites lazily.
        if (!_favoritesHooked)
        {
            _favoritesHooked = true;
            ((INotifyCollectionChanged)_windowVm.HomeTab.Favorites).CollectionChanged += (_, _) =>
            {
                if (_modeIndex == ModeFavorites)
                    UpdateSearchedList();
            };
            RecentServerHistory.Changed += () =>
            {
                if (_modeIndex == ModeRecent)
                    UpdateSearchedList();
            };
        }

        if (_modeIndex == ModeFavorites)
            _windowVm.HomeTab.UpdateFavoritesStatus();
        if (_modeIndex == ModeRecent)
            UpdateRecentStatus();

        UpdateSearchedList();
    }

    public void RefreshPressed()
    {
        if (!RefreshEnabled)
            return;

        _serverListCache.RequestRefresh();
    }

    private void ServerListUpdated(object? sender, NotifyCollectionChangedEventArgs args)
    {
        if (args.Action == NotifyCollectionChangedAction.Reset)
            _serverViewModels.Clear();

        Filters.UpdatePresentFilters(_serverListCache.AllServers);

        UpdateSearchedList();
    }

    private void UpdateSearchedList()
    {
        List<ServerEntryViewModel> shown;

        switch (_modeIndex)
        {
            case ModeFavorites:
                shown = _windowVm.HomeTab.Favorites.Where(f => DoesSearchMatch(f.Name)).ToList();
                break;

            case ModeRecent:
                shown = [];
                foreach (var address in RecentServerHistory.Get(_windowVm.Cfg))
                {
                    if (!_recentViewModels.TryGetValue(address, out var recent))
                    {
                        recent = new ServerEntryViewModel(_windowVm, _recentCache.GetStatusFor(address), _recentCache, _windowVm.Cfg);
                        _recentViewModels.Add(address, recent);
                    }

                    if (DoesSearchMatch(recent.Name))
                        shown.Add(recent);
                }
                break;

            default:
                var sortList = new List<ServerStatusData>();

                foreach (var server in _serverListCache.AllServers)
                {
                    if (!DoesSearchMatch(server.Name))
                        continue;

                    sortList.Add(server);
                }

                Filters.ApplyFilters(sortList);

                shown = new List<ServerEntryViewModel>(sortList.Count);
                foreach (var server in sortList)
                {
                    if (!_serverViewModels.TryGetValue(server.Address, out var vm))
                    {
                        vm = new ServerEntryViewModel(_windowVm, server, _serverListCache, _windowVm.Cfg);
                        _serverViewModels.Add(server.Address, vm);
                    }

                    shown.Add(vm);
                }
                break;
        }

        // Recent keeps its own (newest first) order. Elsewhere: RuCM first, offline last, then the chosen sort.
        if (_modeIndex != ModeRecent)
            shown.Sort(EntryComparer);

        // Entries listen to their status data only while active (the old row view did this on attach).
        var shownSet = new HashSet<ServerEntryViewModel>(shown);
        foreach (var old in SearchedServers)
        {
            if (!shownSet.Contains(old))
                old.IsActive = false;
        }
        foreach (var entry in shown)
        {
            entry.IsActive = true;
        }

        var selected = _selectedServer;
        SearchedServers.SetItems(shown);
        SelectedServer = selected != null && shown.Contains(selected) ? selected : shown.FirstOrDefault();

        OnPropertyChanged(nameof(ListText));
    }

    private int EntryComparer(ServerEntryViewModel a, ServerEntryViewModel b)
    {
        var res = b.IsRuCM.CompareTo(a.IsRuCM);
        if (res != 0)
            return res;

        res = a.IsOffline.CompareTo(b.IsOffline);
        if (res != 0)
            return res;

        if (_sortIndex == 0)
        {
            res = b.CacheData.PlayerCount.CompareTo(a.CacheData.PlayerCount);
            if (res != 0)
                return res;
        }

        res = string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase);
        return res != 0 ? res : string.Compare(a.CacheData.Address, b.CacheData.Address, StringComparison.Ordinal);
    }

    private bool DoesSearchMatch(string? name)
    {
        if (string.IsNullOrWhiteSpace(SearchString))
            return true;

        return name != null &&
               name.Contains(SearchString, StringComparison.CurrentCultureIgnoreCase);
    }
}
