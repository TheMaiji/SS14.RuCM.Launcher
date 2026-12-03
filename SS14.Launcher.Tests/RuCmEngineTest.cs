#nullable enable

using System;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using SS14.Launcher.Models;
using SS14.Launcher.Models.EngineManager;

namespace SS14.Launcher.Tests;

[TestFixture]
public sealed class RuCmEngineTest
{
    [Test]
    public void OfficialVersionDoesNotSelectEnhancedEngine()
    {
        Assert.That(RuCmEngine.IsRuCmVersion(RuCmEngine.CompatibilityVersion), Is.False);
        Assert.That(RuCmEngine.IsRuCmVersion(RuCmEngine.Version), Is.True);
    }


    [TestCase("297.0.1", null, true, true)]
    [TestCase("297.0.1", "enhanced", true, true)]
    [TestCase("297.0.1", "standard", true, false)]
    [TestCase("297.0.1", "typo", true, false)]
    [TestCase("297.0.1", null, false, false)]
    [TestCase("297.0.0", null, true, false)]
    [TestCase("297.0.2", null, true, false)]
    [TestCase("297.0.1.0", null, true, false)]
    [TestCase("297.0.1-rucm.1", null, true, false)]
    public void SelectsEnhancedOnlyForSupportedCompatibilityVersion(
        string version, string? mode, bool supportsEnhanced, bool expected)
    {
        const string trustedServer = "ss14s://game.example/rucm";
        var endpoint = UriHelper.GetServerInfoAddress(trustedServer);
        Assert.That(RuCmEngineSelection.UseEnhanced(version, endpoint, endpoint, trustedServer, mode, supportsEnhanced),
            Is.EqualTo(expected));
    }

    [TestCase("https://game.example.evil/rucm/info")]
    [TestCase("https://game.example:8443/rucm/info")]
    [TestCase("https://game.example/other/info")]
    [TestCase("https://game.example/rucm/info?other=true")]
    [TestCase("http://game.example/rucm/info")]
    public void RequiresBothRequestedAndRespondingEndpointToBeTrusted(string differentEndpoint)
    {
        const string trustedServer = "ss14s://game.example/rucm";
        var endpoint = UriHelper.GetServerInfoAddress(trustedServer);
        var different = new Uri(differentEndpoint);

        Assert.That(RuCmEngineSelection.UseEnhanced("297.0.1", different, endpoint, trustedServer, null, true), Is.False);
        Assert.That(RuCmEngineSelection.UseEnhanced("297.0.1", endpoint, different, trustedServer, null, true), Is.False);
    }

    [TestCase("ss14://game.example", false)]
    [TestCase("ss14://localhost:1212", true)]
    [TestCase("ss14s://game.example:443", true)]
    public void TrustRequiresHttpsOrLoopback(string address, bool expected)
    {
        var endpoint = UriHelper.GetServerInfoAddress(address);
        Assert.That(RuCmEngineSelection.UseEnhanced("297.0.1", endpoint, endpoint, address, null, true),
            Is.EqualTo(expected));
        Assert.That(RuCmEngineSelection.UseEnhanced("297.0.1", endpoint, endpoint, null, null, true), Is.False);
        Assert.That(RuCmEngineSelection.UseEnhanced("297.0.1", endpoint, null, address, null, true), Is.False);
    }

    [Test]
    public void EnhancedEngineResolvesModulesForAdvertisedCompatibilityVersion()
    {
        var manifest = new EngineModuleManifest(new()
        {
            ["Robust.Client.WebView"] = new(new()
            {
                ["297.0.0"] = new(new()),
                ["297.0.1"] = new(new()),
                ["297.0.1.0"] = new(new()),
                ["297.0.2"] = new(new())
            })
        });

        const string module = "Robust.Client.WebView";
        Assert.That(IEngineManager.ResolveEngineModuleVersion(manifest, module, RuCmEngine.Version),
            Is.EqualTo(IEngineManager.ResolveEngineModuleVersion(manifest, module, RuCmEngine.CompatibilityVersion)));
        Assert.That(IEngineManager.ResolveEngineModuleVersion(manifest, module, RuCmEngine.Version),
            Is.EqualTo("297.0.1"));
    }

    [Test]
    public void EnhancedAndOfficialEngineArchivesUseSeparateCacheDirectoriesAndNames()
    {
        var enhanced = RuCmEngine.GetCachePath(LauncherPaths.DirRuCmEngineInstallations);
        var official = Path.Combine(LauncherPaths.DirEngineInstallations, RuCmEngine.CompatibilityVersion + ".zip");

        Assert.That(Path.GetDirectoryName(enhanced), Is.Not.EqualTo(Path.GetDirectoryName(official)));
        Assert.That(Path.GetFileName(enhanced), Is.Not.EqualTo(Path.GetFileName(official)));
        Assert.That(LauncherPaths.PathRuCmPublicKey, Is.Not.EqualTo(LauncherPaths.PathPublicKey));
    }

    [Test]
    public async Task LocalSignedArchiveInstallsAndTamperingIsRejected()
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrEmpty(Environment.GetEnvironmentVariable("RUCM_ENGINE_ARCHIVE")))
            Assert.Ignore("Set RUCM_ENGINE_ARCHIVE to the signed win-x64 engine ZIP to run this test.");

        var cache = Directory.CreateTempSubdirectory();
        using var http = new HttpClient();
        try
        {
            var officialDirectory = cache.CreateSubdirectory("engines");
            var officialArchive = Path.Combine(officialDirectory.FullName, RuCmEngine.CompatibilityVersion + ".zip");
            const string officialContents = "official cache entry";
            await File.WriteAllTextAsync(officialArchive, officialContents);

            var enhancedDirectory = Path.Combine(cache.FullName, "rucm-engines");
            var initial = await RuCmEngine.Install(http, enhancedDirectory, CancellationToken.None);
            Assert.That(initial, Is.EqualTo(new EngineInstallationResult(RuCmEngine.Version, true)));

            var path = RuCmEngine.GetCachePath(enhancedDirectory);
            using (var zip = ZipFile.OpenRead(path))
                Assert.That(zip.GetEntry("Robust.Client.dll"), Is.Not.Null);

            var cached = await RuCmEngine.Install(http, enhancedDirectory, CancellationToken.None);
            Assert.That(cached.Changed, Is.False);

            await using (var stream = File.Open(path, FileMode.Open, FileAccess.ReadWrite))
            {
                var first = stream.ReadByte();
                stream.Position = 0;
                stream.WriteByte((byte)(first ^ 1));
            }

            Assert.ThrowsAsync<UpdateException>(async () =>
                await RuCmEngine.Install(http, enhancedDirectory, CancellationToken.None));
            Assert.That(await File.ReadAllTextAsync(officialArchive), Is.EqualTo(officialContents));
        }
        finally
        {
            cache.Delete(recursive: true);
        }
    }
}
