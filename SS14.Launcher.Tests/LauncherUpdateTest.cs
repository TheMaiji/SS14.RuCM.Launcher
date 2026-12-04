#nullable enable
using System;
using System.IO;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using NUnit.Framework;
using RuCm.LauncherHost;
using LauncherHostProgram = RuCm.LauncherHost.Program;

namespace SS14.Launcher.Tests;

[TestFixture]
public sealed class LauncherUpdateTest
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-04T00:00:00Z");

    [Test]
    public void SignedManifestEnforcesTheSeparateKeyAndBothVersionFloors()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var input = Manifest(new byte[] { 1, 2, 3 });
        var envelope = Sign(input, key);
        Assert.Throws<InvalidDataException>(() => UpdatePackage.ReadManifest(envelope, other.ExportSubjectPublicKeyInfoPem(), Now));
        Assert.Throws<InvalidDataException>(() => UpdatePackage.ReadManifest(envelope, key.ExportSubjectPublicKeyInfoPem(), Now.AddDays(3)));

        var parsed = UpdatePackage.ReadManifest(envelope, key.ExportSubjectPublicKeyInfoPem(), Now);
        Assert.That(parsed, Is.EqualTo(input));
        Assert.That(UpdatePackage.IsNewer(parsed, 6, new Version(0, 40, 4, 0)), Is.True);
        Assert.That(UpdatePackage.IsNewer(parsed, 7, new Version(0, 40, 4, 0)), Is.False);
        Assert.That(UpdatePackage.IsNewer(parsed, 6, new Version(0, 40, 5, 0)), Is.False);
    }

    [TestCase("../outside.dll")]
    [TestCase("SS14.Launcher.exe:stream")]
    [TestCase("loader/../outside.dll")]
    [TestCase("ss14.launcher.exe")]
    public void SignedArchiveWithUnsafeOrAmbiguousPathIsRejected(string name)
    {
        var contents = Zip(name);
        var destination = Path.Combine(TestContext.CurrentContext.WorkDirectory, Guid.NewGuid().ToString("N"));
        using var stream = new MemoryStream(contents);
        Assert.Throws<InvalidDataException>(() => UpdatePackage.VerifyAndExtract(stream, Manifest(contents), destination));
        Assert.That(Directory.Exists(destination), Is.False);
    }

    [Test]
    public void VerifiesTheArchiveBeforeExtraction()
    {
        var contents = Zip();
        var manifest = Manifest(contents);
        var destination = Path.Combine(TestContext.CurrentContext.WorkDirectory, Guid.NewGuid().ToString("N"));
        using var changed = new MemoryStream((byte[])contents.Clone());
        changed.WriteByte(3);
        changed.Position = 0;
        Assert.Throws<InvalidDataException>(() => UpdatePackage.VerifyAndExtract(changed, manifest, destination));
        Assert.That(Directory.Exists(destination), Is.False);
        using var valid = new MemoryStream(contents);
        try
        {
            UpdatePackage.VerifyAndExtract(valid, manifest, destination);
            Assert.That(File.Exists(Path.Combine(destination, "loader", "SS14.Loader.exe")), Is.True);
        }
        finally
        {
            if (Directory.Exists(destination))
                Directory.Delete(destination, true);
        }
    }

    [TestCase(true)]
    [TestCase(false)]
    [Platform("Win")]
    public async Task SignedUpdateSwitchesOnlyAfterTheCandidateReportsReadiness(bool healthy)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var package = Zip();
        var manifest = Manifest(package) with { ExpiresAt = DateTimeOffset.UtcNow.AddDays(1) };
        var root = Directory.CreateTempSubdirectory("signal-update-test-").FullName;
        var statePath = Path.Combine(root, "current.json");
        var current = new LauncherHostProgram.Installed(0, "0.40.4.0", "v0");
        Directory.CreateDirectory(Path.Combine(root, "versions", current.Directory));
        await File.WriteAllTextAsync(statePath, JsonSerializer.Serialize(current));
        Process? child = null;
        using var client = new HttpClient(new UpdateResponseHandler(Sign(manifest, key), package, manifest.Package));
        try
        {
            var policy = new UpdatePolicy("https://signal.test/manifest.json", key.ExportSubjectPublicKeyInfoPem());
            var switched = await LauncherHostProgram.TryUpdate(root, statePath, current, policy, [], client,
                (_, _, _, marker) =>
                {
                    var lease = Path.Combine(Path.GetDirectoryName(marker)!, "host.lease");
                    var error = Assert.Throws<IOException>(() =>
                    {
                        using var probe = File.OpenRead(lease);
                    });
                    Assert.That(error!.HResult & 0xffff, Is.EqualTo(32));
                    var system = Environment.GetFolderPath(Environment.SpecialFolder.System);
                    if (healthy)
                        File.WriteAllText(marker, "");
                    var path = Path.Combine(system, healthy ? "ping.exe" : "where.exe");
                    var start = new ProcessStartInfo(path) { UseShellExecute = false, CreateNoWindow = true };
                    if (healthy)
                    {
                        start.ArgumentList.Add("-n");
                        start.ArgumentList.Add("4");
                        start.ArgumentList.Add("127.0.0.1");
                    }
                    var candidate = Process.Start(start)!;
                    if (healthy)
                        child = Process.GetProcessById(candidate.Id);
                    return candidate;
                });

            var state = JsonSerializer.Deserialize<LauncherHostProgram.Installed>(await File.ReadAllTextAsync(statePath));
            Assert.That(switched, Is.EqualTo(healthy));
            Assert.That(state?.Sequence, Is.EqualTo(healthy ? manifest.Sequence : current.Sequence));
            Assert.That(state?.PreviousDirectory, Is.EqualTo(healthy ? current.Directory : null));
            Assert.That(Directory.Exists(Path.Combine(root, "versions", "v7")), Is.EqualTo(healthy));
            Assert.That(Directory.Exists(Path.Combine(root, "versions", "v0")), Is.True);
            Assert.That(Directory.GetDirectories(root, "stage-*"), Is.Empty);
        }
        finally
        {
            if (child is { HasExited: false })
            {
                child.Kill();
                await child.WaitForExitAsync();
            }
            child?.Dispose();
            Directory.Delete(root, recursive: true);
        }
    }

    private sealed class UpdateResponseHandler(byte[] envelope, byte[] package, string packageName) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var data = request.RequestUri?.AbsoluteUri switch
            {
                "https://signal.test/manifest.json" => envelope,
                var uri when uri == $"https://signal.test/{packageName}" => package,
                _ => throw new InvalidOperationException("Unexpected updater request.")
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(data) });
        }
    }

    private static UpdateManifest Manifest(byte[] contents)
    {
        var hash = Convert.ToHexStringLower(SHA256.HashData(contents));
        return new UpdateManifest(7, "0.40.5.0", "win-x64", Now.AddDays(1), hash + ".zip", contents.Length, hash);
    }

    private static byte[] Sign(UpdateManifest manifest, ECDsa key)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(manifest);
        var signature = key.SignData(payload, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        return JsonSerializer.SerializeToUtf8Bytes(new { payload, signature });
    }

    private static byte[] Zip(string? extra = null)
    {
        using var data = new MemoryStream();
        using (var zip = new ZipArchive(data, ZipArchiveMode.Create, leaveOpen: true))
        {
            zip.CreateEntry("SS14.Launcher.exe");
            zip.CreateEntry("loader/SS14.Loader.exe");
            if (extra != null)
                zip.CreateEntry(extra);
        }
        return data.ToArray();
    }
}
