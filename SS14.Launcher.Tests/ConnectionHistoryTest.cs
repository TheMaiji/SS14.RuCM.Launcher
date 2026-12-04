using System;
using System.Linq;
using NUnit.Framework;
using SS14.Launcher.Models.Data;

namespace SS14.Launcher.Tests;

[TestFixture]
public sealed class ConnectionHistoryTest
{
    [Test]
    public void RoundTripsLatestOutcomesWithoutStoringCredentialsOrPath()
    {
        var now = DateTimeOffset.UtcNow;
        var history = ConnectionHistory.Append("", "ss14s://user:pass@example.com/private?token=secret", "failed", now);
        history = ConnectionHistory.Append(history, "ss14s://play.rumc.dev", "launched", now.AddMinutes(1));

        var rows = ConnectionHistory.Read(history);
        Assert.That(rows.Select(row => row.Outcome), Is.EqualTo(new[] { "launched", "failed" }));
        Assert.That(rows[1].Endpoint, Is.EqualTo("ss14s://example.com"));
        Assert.That(rows[1].Time, Is.EqualTo(now));
    }

    [Test]
    public void BoundsHistoryAndRecoversFromInvalidStoredJson()
    {
        var history = "{";
        for (var i = 0; i < 60; i++)
            history = ConnectionHistory.Append(history, $"ss14://server{i}.example", "cancelled", DateTimeOffset.UtcNow);

        var rows = ConnectionHistory.Read(history);
        Assert.That(rows.Count, Is.EqualTo(50));
        Assert.That(rows[0].Endpoint, Is.EqualTo("ss14://server59.example"));
        Assert.That(rows[49].Endpoint, Is.EqualTo("ss14://server10.example"));
    }
}
