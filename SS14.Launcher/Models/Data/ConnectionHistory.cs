using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace SS14.Launcher.Models.Data;

internal static class ConnectionHistory
{
    private const int Capacity = 50;

    internal static IReadOnlyList<ConnectionHistoryEntry> Read(string json)
    {
        if (string.IsNullOrEmpty(json))
            return [];

        try
        {
            return JsonSerializer.Deserialize<ConnectionHistoryEntry[]>(json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    internal static string Append(string json, string address, string outcome, DateTimeOffset time)
    {
        if (!UriHelper.TryParseSs14Uri(address, out var uri))
            return json;

        // Keep only the endpoint and outcome. Paths, queries and credentials can contain secrets.
        var endpoint = new UriBuilder(uri.Scheme, uri.Host, uri.Port).Uri.GetLeftPart(UriPartial.Authority);
        var record = new ConnectionHistoryEntry(endpoint, outcome, time);
        return JsonSerializer.Serialize(Read(json).Prepend(record).Take(Capacity));
    }
}

internal sealed record ConnectionHistoryEntry(string Endpoint, string Outcome, DateTimeOffset Time);
