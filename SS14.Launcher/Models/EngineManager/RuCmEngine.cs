using System;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using NSec.Cryptography;
using SS14.Launcher.Utility;

namespace SS14.Launcher.Models.EngineManager;

internal static class RuCmEngine
{
    public const string Version = "297.0.1-rucm.1";
    public const string CompatibilityVersion = "297.0.1";
    private const string VersionMarker = "-rucm.";
    private const int ArchiveSize = 7647902;
    private const string Sha256 = "48148531B4BC3C231B5B17D80BFAA6D0F6AF0E00D1F35B6A9DC00A046447A135";
    public const string Signature = "51c2fcc33239ead8c1ca4bbf88c681c4fc42cba0fe2ef1d247c4a3f515158066bad785ef9e81995041defd853d1bb9166373e72f756d806b1436687822debb04";

    public static bool IsRuCmVersion(string version) =>
        version.Contains(VersionMarker, StringComparison.OrdinalIgnoreCase);

    public static bool SupportsCurrentPlatform() => RidUtility.FindBestRid(["win-x64"]) != null;

    public static string GetCachePath(string cacheDirectory) => Path.Combine(cacheDirectory, Version + ".zip");

    public static async Task<EngineInstallationResult> Install(
        HttpClient http, string cacheDirectory, CancellationToken cancel)
    {
        if (!SupportsCurrentPlatform())
            throw new NoEngineForPlatformException("RuCM Enhanced is available for Windows x64.");

        var path = GetCachePath(cacheDirectory);
        if (File.Exists(path))
        {
            await using var cached = File.OpenRead(path);
            await ReadVerified(cached, cancel);
            return new EngineInstallationResult(Version, false);
        }

        byte[] archive;
        var localArchive = Environment.GetEnvironmentVariable("RUCM_ENGINE_ARCHIVE");
        if (!string.IsNullOrEmpty(localArchive))
        {
            await using var stream = File.OpenRead(localArchive);
            archive = await ReadVerified(stream, cancel);
        }
        else
        {
            var downloadUrl = Environment.GetEnvironmentVariable("RUCM_ENGINE_URL");
            if (!Uri.TryCreate(downloadUrl, UriKind.Absolute, out var uri) ||
                uri.Scheme != Uri.UriSchemeHttps || uri.UserInfo.Length != 0)
                throw new UpdateException("Set RUCM_ENGINE_ARCHIVE or configure an HTTPS RUCM_ENGINE_URL.");

            using var response = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancel);
            response.EnsureSuccessStatusCode();
            if (response.RequestMessage?.RequestUri?.Scheme != Uri.UriSchemeHttps)
                throw new UpdateException("RuCM Enhanced requires an HTTPS download.");

            await using var stream = await response.Content.ReadAsStreamAsync(cancel);
            archive = await ReadVerified(stream, cancel);
        }

        Directory.CreateDirectory(cacheDirectory);
        var tempPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllBytesAsync(tempPath, archive, cancel);
            cancel.ThrowIfCancellationRequested();
            File.Move(tempPath, path, overwrite: true);
        }
        finally
        {
            File.Delete(tempPath);
        }

        return new EngineInstallationResult(Version, true);
    }

    private static async Task<byte[]> ReadVerified(Stream stream, CancellationToken cancel)
    {
        var archive = new byte[ArchiveSize];
        try
        {
            await stream.ReadExactlyAsync(archive, cancel);
        }
        catch (EndOfStreamException)
        {
            throw new UpdateException("RuCM Enhanced archive is shorter than expected.");
        }

        if (await stream.ReadAsync(new byte[1], cancel) != 0)
            throw new UpdateException("RuCM Enhanced archive is larger than expected.");

        if (!SHA256.HashData(archive).AsSpan().SequenceEqual(Convert.FromHexString(Sha256)))
            throw new UpdateException("RuCM Enhanced archive SHA-256 does not match.");

        var key = PublicKey.Import(SignatureAlgorithm.Ed25519,
            File.ReadAllBytes(LauncherPaths.PathRuCmPublicKey), KeyBlobFormat.PkixPublicKeyText);
        if (!SignatureAlgorithm.Ed25519.Verify(key, archive, Convert.FromHexString(Signature)))
            throw new UpdateException("RuCM Enhanced archive signature is invalid.");

        return archive;
    }
}
