using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using RuCm.Distribution;

try
{
    switch (args)
    {
        case ["create", var channel, var sequence, var build, var compatibility, var days,
              var archive, var archiveSignature, var archivePublic, var manifestPrivate, var manifestPublic, var output]:
            await Create(channel, sequence, build, compatibility, days, archive, archiveSignature,
                archivePublic, manifestPrivate, manifestPublic, output);
            break;
        case ["verify", var channel, var manifest, var archive, var archivePublic, var manifestPublic]:
            await VerifyOrPublish(channel, manifest, archive, archivePublic, manifestPublic, null);
            break;
        case ["publish", var channel, var manifest, var archive, var archivePublic, var manifestPublic, var root]:
            await VerifyOrPublish(channel, manifest, archive, archivePublic, manifestPublic, root);
            break;
        default:
            Console.Error.WriteLine(
                """
                create <channel> <sequence> <build> <compatibility> <validDays> <archive.zip> <archive.sig> <archive-public.pem> <manifest-private.pem> <manifest-public.pem> <output.json>
                verify <channel> <manifest.json> <archive.zip> <archive-public.pem> <manifest-public.pem>
                publish <channel> <manifest.json> <archive.zip> <archive-public.pem> <manifest-public.pem> <engine-root-directory>
                """);
            return 2;
    }

    return 0;
}
catch (Exception e)
{
    Console.Error.WriteLine(e.Message);
    return 1;
}

static async Task Create(string channel, string sequence, string build, string compatibility, string days,
    string archivePath, string archiveSignaturePath, string archivePublic, string manifestPrivate,
    string manifestPublic, string output)
{
    if (!long.TryParse(sequence, NumberStyles.None, CultureInfo.InvariantCulture, out var publication) ||
        !int.TryParse(days, NumberStyles.None, CultureInfo.InvariantCulture, out var validity) || validity is < 1 or > 30)
        throw new InvalidDataException("Use a positive publication number and a validity of 1–30 days.");

    var key = ManifestFormat.ImportPublicKey(File.ReadAllBytes(manifestPublic));
    var archiveKey = ManifestFormat.ImportPublicKey(File.ReadAllBytes(archivePublic));
    ManifestFormat.RequireSeparateKeys(key, archiveKey);
    var archive = await Read(archivePath, ManifestFormat.MaxArchiveSize);
    var signature = await Read(archiveSignaturePath, 64);
    var sha = Convert.ToHexStringLower(SHA256.HashData(archive));
    var now = DateTimeOffset.UtcNow;
    var release = new EngineManifest(1, channel, publication, build, compatibility, ManifestFormat.Platform,
        new Uri(ManifestFormat.Cdn, $"packages/{sha}.zip").AbsoluteUri, archive.Length, sha,
        Convert.ToHexStringLower(signature), now, now.AddDays(validity));
    ManifestFormat.VerifyArchive(release, archive, archiveKey);

    var payload = ManifestFormat.SerializePayload(release);
    var temporary = Directory.CreateTempSubdirectory("rucm-manifest-");
    try
    {
        var payloadPath = Path.Combine(temporary.FullName, "payload.json");
        var signaturePath = Path.Combine(temporary.FullName, "payload.sig");
        await File.WriteAllBytesAsync(payloadPath, payload);
        var command = new ProcessStartInfo("openssl") { UseShellExecute = false };
        foreach (var arg in new[] { "pkeyutl", "-sign", "-rawin", "-inkey", Path.GetFullPath(manifestPrivate),
                     "-in", payloadPath, "-out", signaturePath })
            command.ArgumentList.Add(arg);

        using var signer = Process.Start(command) ?? throw new InvalidOperationException("Could not start OpenSSL.");
        await signer.WaitForExitAsync();
        if (signer.ExitCode != 0)
            throw new InvalidOperationException("OpenSSL did not sign the manifest.");

        var envelope = ManifestFormat.Pack(payload, await Read(signaturePath, 64));
        ManifestFormat.Verify(envelope, key, channel, DateTimeOffset.UtcNow);
        await AtomicFile.WriteAsync(output, envelope, overwrite: false);
        Console.WriteLine($"Signed {release.Channel} publication {release.Sequence} for {release.BuildId}.");
    }
    finally
    {
        temporary.Delete(recursive: true);
    }
}

static async Task VerifyOrPublish(string channel, string input, string archivePath, string archivePublic,
    string manifestPublic, string? root)
{
    var key = ManifestFormat.ImportPublicKey(File.ReadAllBytes(manifestPublic));
    var archiveKey = ManifestFormat.ImportPublicKey(File.ReadAllBytes(archivePublic));
    ManifestFormat.RequireSeparateKeys(key, archiveKey);
    var container = await Read(input, ManifestFormat.MaxEnvelopeSize);
    var (release, payload) = ManifestFormat.Verify(container, key, channel, DateTimeOffset.UtcNow);
    var archive = await Read(archivePath, release.ArchiveSize);
    ManifestFormat.VerifyArchive(release, archive, archiveKey);

    if (root != null)
    {
        Directory.CreateDirectory(root);
        using var publishLock = new FileStream(Path.Combine(root, ".publish.lock"), FileMode.OpenOrCreate,
            FileAccess.ReadWrite, FileShare.None);
        var manifestPath = Path.Combine(root, channel, "manifest.json");
        if (File.Exists(manifestPath))
        {
            var (previous, previousPayload) = ManifestFormat.Verify(
                await Read(manifestPath, ManifestFormat.MaxEnvelopeSize), key, channel, DateTimeOffset.UtcNow,
                allowExpired: true);
            ManifestFormat.CheckSequence(release, payload, previous, previousPayload);
            if (release.Sequence == previous.Sequence)
                throw new InvalidDataException("Publication number must increase.");
        }

        var expectedUri = new Uri(ManifestFormat.Cdn, $"packages/{release.Sha256}.zip");
        if (ManifestFormat.ArchiveUri(release) != expectedUri)
            throw new InvalidDataException("The publish command requires a content-addressed package URL.");

        var target = Path.Combine(root, "packages", release.Sha256 + ".zip");
        if (File.Exists(target))
            ManifestFormat.VerifyArchive(release, await Read(target, release.ArchiveSize), archiveKey);
        else
            await AtomicFile.WriteAsync(target, archive, overwrite: false);

        ManifestFormat.Verify(container, key, channel, DateTimeOffset.UtcNow);
        await AtomicFile.WriteAsync(manifestPath, container, overwrite: true);
    }

    Console.WriteLine($"{release.Channel} publication {release.Sequence}: {release.BuildId} ({release.CompatibilityVersion}).");
}

static async Task<byte[]> Read(string path, int limit)
{
    await using var stream = File.OpenRead(path);
    return await AtomicFile.ReadBoundedAsync(stream, limit, CancellationToken.None);
}
