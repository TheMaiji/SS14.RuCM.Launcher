using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using NSec.Cryptography;

namespace RuCm.Distribution;

public sealed record VerifiedEngine(string Path, EngineManifest Manifest, bool CachedManifest);

public sealed class EngineDistribution(
    HttpClient http, PublicKey manifestKey, PublicKey archiveKey,
    string cacheDirectory, string stateDirectory, TimeProvider clock)
{
    public async Task<VerifiedEngine> InstallAsync(string channel, string compatibilityVersion, CancellationToken cancel)
    {
        var manifestUri = ManifestFormat.ManifestUri(channel);
        ManifestFormat.RequireSeparateKeys(manifestKey, archiveKey);
        Directory.CreateDirectory(stateDirectory);
        // Shared across channels so simultaneous installs cannot race a cache write.
        using var updateLock = new FileStream(Path.Combine(stateDirectory, "update.lock"), FileMode.OpenOrCreate,
            FileAccess.ReadWrite, FileShare.None);
        var statePath = Path.Combine(stateDirectory, channel + ".json");
        var previous = await ReadStateAsync(statePath, cancel);
        var previousRelease = previous == null ? default :
            ManifestFormat.Verify(previous, manifestKey, channel, clock.GetUtcNow(), allowExpired: true);

        byte[] container;
        bool cachedManifest = false;
        try
        {
            container = await DownloadAsync(manifestUri, ManifestFormat.MaxEnvelopeSize, exact: false, cancel);
        }
        catch (CdnUnavailableException) when (previous != null)
        {
            container = previous;
            cachedManifest = true;
        }

        var (manifest, payload) = ManifestFormat.Verify(container, manifestKey, channel, clock.GetUtcNow());
        if (previous != null)
            ManifestFormat.CheckSequence(manifest, payload, previousRelease.Manifest!, previousRelease.Payload!);

        // Record the signed high-water mark even if the archive later fails to install.
        if (previous == null || manifest.Sequence > previousRelease.Manifest!.Sequence)
            await AtomicFile.WriteAsync(statePath, container, overwrite: true, cancel);

        if (manifest.CompatibilityVersion != compatibilityVersion)
            throw new InvalidDataException($"RuCM {channel} offers {manifest.CompatibilityVersion}; the server requires {compatibilityVersion}.");

        var path = Path.Combine(cacheDirectory, manifest.Sha256 + ".zip");
        if (File.Exists(path))
        {
            await using var stream = File.OpenRead(path);
            var archive = await AtomicFile.ReadExactAsync(stream, manifest.ArchiveSize, cancel);
            ManifestFormat.VerifyArchive(manifest, archive, archiveKey);
        }
        else
        {
            if (cachedManifest)
                throw new InvalidDataException("The CDN is unavailable and the approved RuCM archive is not cached.");

            var archive = await DownloadAsync(ManifestFormat.ArchiveUri(manifest), manifest.ArchiveSize, exact: true, cancel);
            ManifestFormat.VerifyArchive(manifest, archive, archiveKey);
            await AtomicFile.WriteAsync(path, archive, overwrite: false, cancel);
        }

        if (manifest.ExpiresAt <= clock.GetUtcNow())
            throw new InvalidDataException("RuCM manifest expired during installation.");

        return new VerifiedEngine(path, manifest, cachedManifest);
    }

    private static async Task<byte[]?> ReadStateAsync(string path, CancellationToken cancel)
    {
        try
        {
            await using var stream = File.OpenRead(path);
            return await AtomicFile.ReadBoundedAsync(stream, ManifestFormat.MaxEnvelopeSize, cancel);
        }
        catch (FileNotFoundException)
        {
            return null;
        }
    }

    private async Task<byte[]> DownloadAsync(Uri uri, int size, bool exact, CancellationToken cancel)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(exact ? TimeSpan.FromMinutes(5) : TimeSpan.FromSeconds(15));
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            if (!exact)
                request.Headers.CacheControl = new() { NoCache = true };

            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (response.RequestMessage?.RequestUri != uri)
                throw new InvalidDataException("RuCM CDN redirects are forbidden.");

            if (response.StatusCode is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests ||
                (int)response.StatusCode >= 500)
                throw new CdnUnavailableException($"RuCM CDN returned {(int)response.StatusCode}.");

            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength is long length && (length > size || (exact && length != size)))
                throw new InvalidDataException("RuCM CDN returned an invalid content size.");

            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
            return exact
                ? await AtomicFile.ReadExactAsync(stream, size, timeout.Token)
                : await AtomicFile.ReadBoundedAsync(stream, size, timeout.Token);
        }
        catch (HttpRequestException e) when (e.HttpRequestError is HttpRequestError.ConnectionError or HttpRequestError.NameResolutionError)
        {
            throw new CdnUnavailableException("RuCM CDN is unreachable.", e);
        }
        catch (OperationCanceledException e) when (!cancel.IsCancellationRequested && timeout.IsCancellationRequested)
        {
            throw new CdnUnavailableException("RuCM CDN request timed out.", e);
        }
    }

    private sealed class CdnUnavailableException(string message, Exception? inner = null) : IOException(message, inner);
}
