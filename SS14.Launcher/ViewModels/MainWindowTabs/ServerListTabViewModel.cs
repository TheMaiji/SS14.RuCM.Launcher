using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using Avalonia.Threading;
using DynamicData;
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

    public bool SpinnerVisible => _serverListCache.Status < RefreshListStatus.Updated;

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

    public MainWindowViewModel MainWindow => _windowVm;

    private bool _favoritesOnly;
    public bool FavoritesOnly
    {
        get => _favoritesOnly;
        set
        {
            if (SetProperty(ref _favoritesOnly, value))
                UpdateSearchedList();
        }
    }

    private bool _showAllServers;
    public bool ShowAllServers
    {
        get => _showAllServers;
        set
        {
            if (SetProperty(ref _showAllServers, value))
                UpdateSearchedList();
        }
    }

    public int SortIndex
    {
        get => Math.Clamp(_windowVm.Cfg.GetCVar(CVars.SignalServerSort), 0, 1);
        set
        {
            if (value is < 0 or > 1 || SortIndex == value)
                return;

            _windowVm.Cfg.SetCVar(CVars.SignalServerSort, value);
            _windowVm.Cfg.CommitConfig();
            OnPropertyChanged();
            UpdateSearchedList();
        }
    }

    private ServerEntryViewModel? _selectedServer;

    public ServerEntryViewModel? SelectedServer
    {
        get => _selectedServer;
        set
        {
            if (ReferenceEquals(_selectedServer, value))
                return;

            if (_selectedServer is { } previous)
            {
                previous.IsExpanded = false;
                previous.IsActive = false;
            }

            SetProperty(ref _selectedServer, value);
            if (value is { } selected)
            {
                selected.IsActive = true;
                selected.IsExpanded = true;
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
        _windowVm.Cfg.FavoriteServers.Connect().Subscribe(_ =>
        {
            if (FavoritesOnly)
                Dispatcher.UIThread.Post(UpdateSearchedList);
        });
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
        var sortList = new List<ServerStatusData>();

        foreach (var server in _serverListCache.AllServers)
        {
            if (!DoesSearchMatch(server) || (FavoritesOnly && !_windowVm.Cfg.FavoriteServers.Lookup(server.Address).HasValue))
                continue;

            sortList.Add(server);
        }

        Filters.ApplyFilters(sortList, ShowAllServers);



        var searchedServers = new List<ServerEntryViewModel>(sortList.Count);
        foreach (var server in sortList)
        {
            if (!_serverViewModels.TryGetValue(server.Address, out var vm))
            {
                vm = new ServerEntryViewModel(_windowVm, server, _serverListCache, _windowVm.Cfg);
                _serverViewModels.Add(server.Address, vm);
            }

            searchedServers.Add(vm);
        }

        if (FavoritesOnly)
        {
            // Manually added favorites remain available even when they are absent from the hub.
            var hubAddresses = _serverListCache.AllServers.Select(server => server.Address).ToHashSet(StringComparer.Ordinal);
            searchedServers.AddRange(_windowVm.HomeTab.Favorites.Where(favorite =>
                !hubAddresses.Contains(favorite.ServerAddress) && DoesSearchMatch(favorite.CacheData)));
        }

        var previousAddress = SelectedServer?.ServerAddress;
        var prioritized = searchedServers.OrderByDescending(server => server.IsRuCm);
        var ordered = SortIndex == 0
            ? prioritized.ThenByDescending(server => server.CacheData.PlayerCount)
            : prioritized;
        SearchedServers.SetItems(ordered
            .ThenBy(server => server.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(server => server.ServerAddress, StringComparer.Ordinal));
        SelectedServer = SearchedServers.FirstOrDefault(server => server.ServerAddress == previousAddress)
            ?? SearchedServers.FirstOrDefault();

        OnPropertyChanged(nameof(ListText));
    }

    private bool DoesSearchMatch(ServerStatusData data)
    {
        if (string.IsNullOrWhiteSpace(SearchString))
            return true;

        if (data.Address.Contains(SearchString.Trim(), StringComparison.OrdinalIgnoreCase))
            return true;

        return data.Name != null &&
               data.Name.Contains(SearchString, StringComparison.CurrentCultureIgnoreCase);
    }
}
