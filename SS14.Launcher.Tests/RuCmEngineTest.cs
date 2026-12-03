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

    [Test]
    public async Task LocalSignedArchiveInstallsAndTamperingIsRejected()
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrEmpty(Environment.GetEnvironmentVariable("RUCM_ENGINE_ARCHIVE")))
            Assert.Ignore("Set RUCM_ENGINE_ARCHIVE to the signed win-x64 engine ZIP to run this test.");

        var cache = Directory.CreateTempSubdirectory();
        using var http = new HttpClient();
        try
        {
            var initial = await RuCmEngine.Install(RuCmEngine.Version, http, cache.FullName, CancellationToken.None);
            Assert.That(initial, Is.EqualTo(new EngineInstallationResult(RuCmEngine.Version, true)));

            var path = Path.Combine(cache.FullName, RuCmEngine.Version + ".zip");
            using (var zip = ZipFile.OpenRead(path))
                Assert.That(zip.GetEntry("Robust.Client.dll"), Is.Not.Null);

            var cached = await RuCmEngine.Install(RuCmEngine.Version, http, cache.FullName, CancellationToken.None);
            Assert.That(cached.Changed, Is.False);

            await using (var stream = File.Open(path, FileMode.Open, FileAccess.ReadWrite))
            {
                var first = stream.ReadByte();
                stream.Position = 0;
                stream.WriteByte((byte)(first ^ 1));
            }

            Assert.ThrowsAsync<UpdateException>(async () =>
                await RuCmEngine.Install(RuCmEngine.Version, http, cache.FullName, CancellationToken.None));
        }
        finally
        {
            cache.Delete(recursive: true);
        }
    }
}
