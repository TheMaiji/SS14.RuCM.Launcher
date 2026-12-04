using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace RuCm.LauncherHost;

public sealed record UpdatePolicy(string ManifestUrl, string PublicKey);
public sealed record UpdateManifest(long Sequence, string Version, string Platform, DateTimeOffset ExpiresAt,
    string Package, long Size, string Sha256);

public static class UpdatePackage
{
    public const long MaximumPackageSize = 512 * 1024 * 1024;
    private const long MaximumUnpackedSize = 1024 * 1024 * 1024;

    public static UpdateManifest ReadManifest(byte[] signedManifest, string publicKey, DateTimeOffset now)
    {
        using var envelope = JsonDocument.Parse(signedManifest);
        var body = envelope.RootElement.GetProperty("payload").GetBytesFromBase64();
        var signature = envelope.RootElement.GetProperty("signature").GetBytesFromBase64();
        using var verifier = ECDsa.Create();
        verifier.ImportFromPem(publicKey);
        if (verifier.KeySize != 256 || !verifier.VerifyData(body, signature, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence))
            throw new InvalidDataException("Invalid launcher manifest signature.");

        var manifest = JsonSerializer.Deserialize<UpdateManifest>(body)
            ?? throw new InvalidDataException("Missing launcher manifest.");
        if (manifest.Sequence < 1 || !Version.TryParse(manifest.Version, out var version)
            || version.Build < 0 || version.Revision < 0
            || manifest.Platform != "win-x64" || manifest.ExpiresAt <= now
            || manifest.Size < 1 || manifest.Size > MaximumPackageSize
            || manifest.Sha256?.Length != 64 || !manifest.Sha256.All(Uri.IsHexDigit)
            || manifest.Package != manifest.Sha256.ToLowerInvariant() + ".zip")
            throw new InvalidDataException("Invalid or expired launcher manifest.");
        return manifest;
    }

    public static bool IsNewer(UpdateManifest candidate, long installedSequence, Version installedVersion) =>
        candidate.Sequence > installedSequence && Version.Parse(candidate.Version) > installedVersion;

    public static void VerifyAndExtract(Stream archive, UpdateManifest manifest, string destination)
    {
        if (archive.Length != manifest.Size
            || !CryptographicOperations.FixedTimeEquals(SHA256.HashData(archive), Convert.FromHexString(manifest.Sha256)))
            throw new InvalidDataException("Launcher package size or SHA-256 mismatch.");

        archive.Position = 0;
        using var zip = new ZipArchive(archive, ZipArchiveMode.Read, leaveOpen: true);
        if (zip.Entries.Count > 10000)
            throw new InvalidDataException("Launcher package has too many entries.");

        long expanded = 0;
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in zip.Entries)
        {
            var name = entry.FullName.TrimEnd('/');
            var parts = name.Split('/');
            if (parts.Any(part => string.IsNullOrWhiteSpace(part) || part is "." or ".."
                    || part.EndsWith('.') || part.EndsWith(' ') || part.Any(char.IsControl)
                    || part.IndexOfAny([':', '\\', '<', '>', '"', '|', '?', '*']) != -1)
                || !names.Add(name) || ((entry.ExternalAttributes >> 16) & 0xf000) == 0xa000
                || entry.Length > MaximumUnpackedSize - expanded)
                throw new InvalidDataException("Invalid launcher package entry.");
            expanded += entry.Length;
        }

        zip.ExtractToDirectory(destination);
        foreach (var required in new[] { "SS14.Launcher.exe", "loader/SS14.Loader.exe" })
            if (!File.Exists(Path.Combine(destination, required)))
                throw new InvalidDataException("Launcher package is incomplete.");
    }
}
