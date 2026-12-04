#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using NSec.Cryptography;
using NUnit.Framework;
using RuCm.Distribution;
using SS14.Launcher.Models.EngineManager;

namespace SS14.Launcher.Tests;

[TestFixture]
public sealed class RuCmEngineTest
{
    private static readonly Uri Info = new("https://play.rumc.dev/info");

    [TestCase("ss14s://play.rumc.dev", true)]
    [TestCase("ss14s://play.rumc.dev:443/", true)]
    [TestCase("ss14://play.rumc.dev", false)]
    [TestCase("ss14s://play.rumc.dev:8443", false)]
    [TestCase("ss14s://play.rumc.dev.invalid", false)]
    [TestCase("ss14s://play.rumc.dev/other", false)]
    [TestCase("ss14s:play.rumc.dev", false)]
    public void ShowsEngineSelectionOnlyForTrustedServer(string address, bool trusted)
    {
        Assert.That(RuCmEngineSelection.IsTrustedServer(address), Is.EqualTo(trusted));
    }

    [TestCase("ss14://91.214.70.21:1212/", "https://hub.spacestation14.com/", true)]
    [TestCase("ss14://91.214.70.21:1212/", "https://hub.fallback.spacestation14.com/", true)]
    [TestCase("ss14://91.214.70.21:1212/", "https://other.example/", false)]
    [TestCase("ss14://91.214.70.21:1212/", null, false)]
    [TestCase("ss14://91.214.70.21:1212/other", "https://hub.spacestation14.com/", false)]
    public void MapsOnlyTheConfirmedOfficialHubListingToHttps(string address, string? hub, bool mapped)
    {
        var resolved = RuCmEngineSelection.ResolveHubAddress(address, hub);
        Assert.That(resolved, Is.EqualTo(mapped ? ConfigConstants.RuCmTrustedServer : address));
        Assert.That(RuCmEngineSelection.IsTrustedServer(address), Is.False);
    }

    [TestCase(0, true, "stable")]
    [TestCase(1, true, "experimental")]
    [TestCase(2, true, null)]
    [TestCase(0, false, null)]
    public void SelectsConfiguredEngineForTrustedServer(int mode, bool supported, string? channel)
    {
        Assert.That(RuCmEngineSelection.SelectChannel(Info, Info, mode, supported), Is.EqualTo(channel));
    }

    [TestCase("https://play.rumc.dev.evil/info")]
    [TestCase("https://play.rumc.dev:8443/info")]
    [TestCase("https://play.rumc.dev/other/info")]
    [TestCase("https://play.rumc.dev/info?other=true")]
    [TestCase("http://play.rumc.dev/info")]
    public void RequiresBothRequestedAndRespondingEndpointToBeTrusted(string url)
    {
        var other = new Uri(url);
        Assert.That(RuCmEngineSelection.SelectChannel(Info, other, 0, true), Is.Null);
        Assert.That(RuCmEngineSelection.SelectChannel(other, Info, 0, true), Is.Null);
    }

    [Test]
    public async Task InstallsFirstReleaseAndUpdatesWithoutRebuildingLauncher()
    {
        using var fixture = new DistributionFixture();
        var first = fixture.Release("stable", 1, 1);
        var initiallyInstalled = await fixture.Install();
        Assert.That(await File.ReadAllBytesAsync(initiallyInstalled.Path), Is.EqualTo(first.Archive));

        var second = fixture.Release("stable", 2, 2, "298.0.2");
        var updated = await fixture.Install(compatibility: "298.0.2");
        Assert.That(updated.Manifest.BuildId, Is.EqualTo("298.0.2-rucm.2"));
        Assert.That(updated.Path, Is.Not.EqualTo(initiallyInstalled.Path));
        Assert.That(await File.ReadAllBytesAsync(updated.Path), Is.EqualTo(second.Archive));
        Assert.That(File.Exists(initiallyInstalled.Path), Is.True);
        Assert.That(fixture.OfficialArchiveContents(), Is.EqualTo("official"));
    }

    [Test]
    public async Task ReusesVerifiedCacheAndFallsBackToUnexpiredCachedManifestDuringOutage()
    {
        using var fixture = new DistributionFixture();
        fixture.Release("stable", 1, 1);
        var initial = await fixture.Install();

        var repeat = await fixture.Install();
        Assert.That(repeat.Path, Is.EqualTo(initial.Path));
        Assert.That(fixture.Server.ArchiveRequests, Is.EqualTo(1));

        fixture.Server.Unavailable = true;
        var offline = await fixture.Install();
        Assert.That(offline.CachedManifest, Is.True);
        Assert.That(offline.Path, Is.EqualTo(initial.Path));
    }

    [Test]
    public async Task RejectsDamagedCachedArchive()
    {
        using var fixture = new DistributionFixture();
        fixture.Release("stable", 1, 1);
        var install = await fixture.Install();
        await File.WriteAllBytesAsync(install.Path, [9, 9, 9]);

        Assert.ThrowsAsync<InvalidDataException>(async () => await fixture.Install());
        Assert.That(fixture.Server.ArchiveRequests, Is.EqualTo(1));
    }

    [Test]
    public async Task RejectsTamperedManifestWithoutUsingPreviouslyVerifiedCache()
    {
        using var fixture = new DistributionFixture();
        fixture.Release("stable", 1, 1);
        await fixture.Install();
        var release = fixture.Release("stable", 2, 2);
        using var envelope = JsonDocument.Parse(release.Envelope);
        var signature = envelope.RootElement.GetProperty("signature").GetBytesFromBase64();
        fixture.Server.Add(ManifestFormat.ManifestUri("stable"), ManifestFormat.Pack([1, 2, 3], signature));

        Assert.ThrowsAsync<InvalidDataException>(async () => await fixture.Install());
        Assert.That(fixture.Server.ArchiveRequests, Is.EqualTo(1));
    }

    [Test]
    public void RejectsInvalidArchiveSignature()
    {
        using var fixture = new DistributionFixture();
        fixture.Release("stable", 1, 1, invalidArchiveSignature: true);

        Assert.ThrowsAsync<InvalidDataException>(async () => await fixture.Install());
        Assert.That(fixture.CachedFiles(), Is.Empty);
    }

    [Test]
    public void RejectsIncompatibleManifestBeforeDownload()
    {
        using var fixture = new DistributionFixture();
        fixture.Release("stable", 1, 1, "298.0.0");
        Assert.ThrowsAsync<InvalidDataException>(async () => await fixture.Install());
        Assert.That(fixture.Server.ArchiveRequests, Is.Zero);
    }

    [Test]
    public void RejectsCdnOutageWithoutApprovedCache()
    {
        using var fixture = new DistributionFixture();
        fixture.Server.Unavailable = true;
        Assert.CatchAsync<IOException>(async () => await fixture.Install());
        Assert.That(fixture.CachedFiles(), Is.Empty);
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task RejectsExpiredManifestEvenDuringOutage(bool outage)
    {
        using var fixture = new DistributionFixture();
        fixture.Release("stable", 1, 1);
        await fixture.Install();
        fixture.Clock.Now += TimeSpan.FromDays(2);
        fixture.Server.Unavailable = outage;

        Assert.ThrowsAsync<InvalidDataException>(async () => await fixture.Install());
    }

    [Test]
    public async Task RejectsReplayAndConflictingSequenceEvenAfterClearingArchiveCache()
    {
        using var fixture = new DistributionFixture();
        var first = fixture.Release("stable", 1, 1);
        await fixture.Install();
        fixture.Release("stable", 2, 2);
        await fixture.Install();

        Directory.Delete(fixture.Cache, recursive: true);
        fixture.Server.Add(ManifestFormat.ManifestUri("stable"), first.Envelope);
        Assert.ThrowsAsync<InvalidDataException>(async () => await fixture.Install());

        fixture.Release("stable", 2, 3);
        Assert.ThrowsAsync<InvalidDataException>(async () => await fixture.Install());
    }

    [Test]
    public async Task AllowsManagedRollbackWithNewPublication()
    {
        using var fixture = new DistributionFixture();
        fixture.Release("stable", 1, 1);
        var first = await fixture.Install();
        fixture.Release("stable", 2, 2);
        await fixture.Install();
        fixture.Release("stable", 3, 1);
        var rollback = await fixture.Install();
        Assert.That(rollback.Manifest.Sequence, Is.EqualTo(3));
        Assert.That(rollback.Path, Is.EqualTo(first.Path));
        Assert.That(fixture.Server.ArchiveRequests, Is.EqualTo(2));
    }

    [Test]
    public async Task InterruptedDownloadLeavesNoArchiveAndRetainsPublicationFloor()
    {
        using var fixture = new DistributionFixture();
        var release = fixture.Release("stable", 2, 2);
        fixture.Server.InterruptArchive = true;
        Assert.CatchAsync<OperationCanceledException>(async () => await fixture.Install());
        Assert.That(fixture.CachedFiles(), Is.Empty);

        fixture.Server.InterruptArchive = false;
        fixture.Release("stable", 1, 1);
        Assert.ThrowsAsync<InvalidDataException>(async () => await fixture.Install());

        fixture.Server.Add(ManifestFormat.ManifestUri("stable"), release.Envelope);
        Assert.That((await fixture.Install()).Manifest.Sequence, Is.EqualTo(2));
    }

    [Test]
    public async Task UsesSeparatePublicationNumbersForEachChannel()
    {
        using var fixture = new DistributionFixture();
        fixture.Release("stable", 20, 1);
        fixture.Release("experimental", 1, 2);
        var stable = await fixture.Install();
        var experimental = await fixture.Install("experimental");
        Assert.That(experimental.Path, Is.Not.EqualTo(stable.Path));
        Assert.That((await fixture.Install()).Manifest.Sequence, Is.EqualTo(20));

        fixture.Server.Add(ManifestFormat.ManifestUri("stable"), fixture.Release("experimental", 2, 3).Envelope);
        Assert.ThrowsAsync<InvalidDataException>(async () => await fixture.Install());
    }

    [TestCase("http://cdn.rumc.dev/engine/archive.zip")]
    [TestCase("https://cdn.rumc.dev.evil/engine/archive.zip")]
    [TestCase("https://cdn.rumc.dev/other/archive.zip")]
    [TestCase("https://cdn.rumc.dev:8443/engine/archive.zip")]
    public void RejectsUnapprovedSignedArchiveUrls(string url)
    {
        using var fixture = new DistributionFixture();
        fixture.Release("stable", 1, 1, archiveUrl: url);
        Assert.ThrowsAsync<InvalidDataException>(async () => await fixture.Install());
        Assert.That(fixture.Server.ArchiveRequests, Is.Zero);
    }

    [Test]
    public void RejectsCdnRedirects()
    {
        using var fixture = new DistributionFixture();
        fixture.Release("stable", 1, 1);
        fixture.Server.Redirect = true;
        Assert.ThrowsAsync<InvalidDataException>(async () => await fixture.Install());
    }

    [Test]
    public void CompatibilityVersionControlsOfficialModules()
    {
        var manifest = new EngineModuleManifest(new()
        {
            ["Robust.Client.WebView"] = new(new()
            {
                ["297.0.0"] = new(new()),
                ["297.0.1"] = new(new()),
                ["297.0.2"] = new(new())
            })
        });
        Assert.That(IEngineManager.ResolveEngineModuleVersion(manifest, "Robust.Client.WebView", "297.0.1"),
            Is.EqualTo("297.0.1"));
        Assert.That(LauncherPaths.DirEngineInstallations, Is.Not.EqualTo(LauncherPaths.DirRuCmEngineInstallations));
        Assert.That(LauncherPaths.DirRuCmEngineState, Is.Not.EqualTo(LauncherPaths.DirRuCmEngineInstallations));
    }

    private sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 12, 4, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class DistributionFixture : IDisposable
    {
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory();
        private readonly Key _manifest = Key.Create(SignatureAlgorithm.Ed25519);
        private readonly Key _archive = Key.Create(SignatureAlgorithm.Ed25519);
        private readonly HttpClient _http;
        private readonly EngineDistribution _distribution;
        private readonly string _officialPath;
        public TestClock Clock { get; } = new();
        public FakeCdn Server { get; } = new();
        public string Cache => Path.Combine(_root.FullName, "rucm-engines");

        public DistributionFixture()
        {
            _http = new HttpClient(Server);
            var official = _root.CreateSubdirectory("engines");
            _officialPath = Path.Combine(official.FullName, "297.0.1.zip");
            File.WriteAllText(_officialPath, "official");
            _distribution = new EngineDistribution(_http, _manifest.PublicKey, _archive.PublicKey,
                Cache, Path.Combine(_root.FullName, "state"), Clock);
        }

        public (byte[] Envelope, byte[] Archive) Release(string channel, long sequence, int revision,
            string compatibility = "297.0.1", bool invalidArchiveSignature = false, string? archiveUrl = null)
        {
            byte[] data = [(byte)revision, 42, 0];
            var signature = SignatureAlgorithm.Ed25519.Sign(_archive, invalidArchiveSignature ? [7] : data);
            var hash = Convert.ToHexStringLower(SHA256.HashData(data));
            var url = new Uri(archiveUrl ?? new Uri(ManifestFormat.Cdn, $"packages/{hash}.zip").AbsoluteUri);
            var manifest = new EngineManifest(1, channel, sequence, $"{compatibility}-rucm.{revision}", compatibility,
                ManifestFormat.Platform, url.AbsoluteUri, data.Length, hash, Convert.ToHexStringLower(signature),
                Clock.Now, Clock.Now.AddDays(1));
            var payload = ManifestFormat.SerializePayload(manifest);
            var envelope = ManifestFormat.Pack(payload, SignatureAlgorithm.Ed25519.Sign(_manifest, payload));
            Server.Add(ManifestFormat.ManifestUri(channel), envelope);
            Server.Add(url, data);
            return (envelope, data);
        }

        public Task<VerifiedEngine> Install(string channel = "stable", string compatibility = "297.0.1") =>
            _distribution.InstallAsync(channel, compatibility, CancellationToken.None);

        public string[] CachedFiles() => Directory.Exists(Cache) ? Directory.GetFiles(Cache) : [];
        public string OfficialArchiveContents() => File.ReadAllText(_officialPath);

        public void Dispose()
        {
            _http.Dispose();
            _manifest.Dispose();
            _archive.Dispose();
            _root.Delete(recursive: true);
        }
    }

    private sealed class FakeCdn : HttpMessageHandler
    {
        private readonly Dictionary<Uri, byte[]> _responses = new();
        public bool Unavailable;
        public bool InterruptArchive;
        public bool Redirect;
        public int ArchiveRequests;

        public void Add(Uri uri, byte[] bytes) => _responses[uri] = bytes;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            if (uri.AbsolutePath.EndsWith(".zip", StringComparison.Ordinal))
            {
                ArchiveRequests++;
                if (InterruptArchive)
                    throw new OperationCanceledException("Interrupted test download.");
            }

            var result = new HttpResponseMessage
            {
                RequestMessage = Redirect ? new HttpRequestMessage(HttpMethod.Get, "https://other.example/manifest.json") : request,
                StatusCode = Unavailable ? HttpStatusCode.ServiceUnavailable :
                    _responses.ContainsKey(uri) ? HttpStatusCode.OK : HttpStatusCode.NotFound,
                Content = new ByteArrayContent(_responses.GetValueOrDefault(uri) ?? [])
            };
            return Task.FromResult(result);
        }
    }
}
