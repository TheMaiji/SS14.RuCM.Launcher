using System;
using System.Collections.Generic;
using System.Linq;

namespace SS14.Launcher.Models.Data;

/// <summary>
/// Short list of the servers the player joined last, stored in <see cref="CVars.RecentServers"/>.
/// </summary>
public static class RecentServerHistory
{
    public const int MaxEntries = 10;

    public static event Action? Changed;

    public static IReadOnlyList<string> Get(DataManager cfg)
    {
        return cfg.GetCVar(CVars.RecentServers)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    public static void Add(DataManager cfg, string address)
    {
        var list = Get(cfg).Where(a => a != address).Prepend(address).Take(MaxEntries);
        cfg.SetCVar(CVars.RecentServers, string.Join('\n', list));
        cfg.CommitConfig();
        Changed?.Invoke();
    }
}
