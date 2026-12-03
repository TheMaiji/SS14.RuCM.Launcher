using System;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using NSec.Cryptography;

namespace RuCm.Distribution;

public sealed record EngineManifest(
    int SchemaVersion, string Channel, long Sequence, string BuildId, string CompatibilityVersion,
    string Platform, string ArchiveUrl, int ArchiveSize, string Sha256, string ArchiveSignature,
    DateTimeOffset PublishedAt, DateTimeOffset ExpiresAt);

public static class ManifestFormat
{
    public static readonly Uri Cdn = new("https://cdn.rumc.dev/engine/");
    public const string Platform = "win-x64";
    public const int MaxEnvelopeSize = 32 * 1024;
    public const int MaxArchiveSize = 256 * 1024 * 1024;
    private static readonly ManifestJsonContext Json = new(new JsonSerializerOptions
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        AllowDuplicateProperties = false
    });

    public static bool IsChannel(string channel) => channel is "stable" or "experimental";

    public static Uri ManifestUri(string channel) => IsChannel(channel)
        ? new Uri(Cdn, $"{channel}/manifest.json")
        : throw new InvalidDataException("Invalid RuCM release channel.");

    public static byte[] SerializePayload(EngineManifest manifest) => JsonSerializer.SerializeToUtf8Bytes(manifest, Json.EngineManifest);

    public static byte[] Pack(byte[] payload, byte[] signature) =>
        JsonSerializer.SerializeToUtf8Bytes(new ManifestEnvelope(payload, signature), Json.ManifestEnvelope);

    public static (EngineManifest Manifest, byte[] Payload) Verify(
        byte[] container, PublicKey key, string channel, DateTimeOffset now, bool allowExpired = false)
    {
        if (container.Length > MaxEnvelopeSize)
            throw new InvalidDataException("RuCM manifest envelope is too large.");

        var envelope = JsonSerializer.Deserialize(container, Json.ManifestEnvelope)
            ?? throw new InvalidDataException("RuCM manifest envelope is empty.");

        if (envelope.Signature.Length != 64 ||
            !SignatureAlgorithm.Ed25519.Verify(key, envelope.Payload, envelope.Signature))
            throw new InvalidDataException("Invalid RuCM manifest signature.");

        var manifest = JsonSerializer.Deserialize(envelope.Payload, Json.EngineManifest)
            ?? throw new InvalidDataException("RuCM manifest payload is empty.");

        if (manifest.SchemaVersion != 1 || !IsChannel(channel) || manifest.Channel != channel ||
            manifest.Sequence <= 0 || manifest.Platform != Platform ||
            !Version.TryParse(manifest.CompatibilityVersion, out var version) ||
            version.Build < 0 || version.ToString() != manifest.CompatibilityVersion ||
            !manifest.BuildId.StartsWith(manifest.CompatibilityVersion + "-rucm.", StringComparison.Ordinal) ||
            manifest.BuildId.Length > 96 ||
            !Regex.IsMatch(manifest.BuildId, @"\A[0-9]+\.[0-9]+\.[0-9]+(?:\.[0-9]+)?-rucm\.[a-z0-9]+(?:[.-][a-z0-9]+)*\z") ||
            manifest.ArchiveSize is <= 0 or > MaxArchiveSize ||
            !IsHex(manifest.Sha256, 64) || !IsHex(manifest.ArchiveSignature, 128))
            throw new InvalidDataException("Invalid RuCM manifest metadata.");

        ArchiveUri(manifest);
        if (manifest.PublishedAt > now.AddMinutes(5) ||
            manifest.ExpiresAt <= manifest.PublishedAt ||
            manifest.ExpiresAt - manifest.PublishedAt > TimeSpan.FromDays(30) ||
            (!allowExpired && manifest.ExpiresAt <= now))
            throw new InvalidDataException("RuCM manifest is expired or has invalid publication times.");

        return (manifest, envelope.Payload);
    }

    public static Uri ArchiveUri(EngineManifest manifest)
    {
        if (!Uri.TryCreate(manifest.ArchiveUrl, UriKind.Absolute, out var uri) ||
            !Cdn.IsBaseOf(uri) || uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 ||
            uri.Port != Cdn.Port || uri.Scheme != Uri.UriSchemeHttps ||
            !Regex.IsMatch(uri.AbsolutePath, @"\A/engine/(?:[a-zA-Z0-9_-]+/)*[a-zA-Z0-9_.-]+\.zip\z") ||
            manifest.ArchiveUrl != uri.AbsoluteUri)
            throw new InvalidDataException("RuCM engine archive URL is outside the allowed CDN path.");

        return uri;
    }

    public static void CheckSequence(EngineManifest manifest, byte[] payload, EngineManifest previous, byte[] previousPayload)
    {
        if (manifest.Sequence < previous.Sequence ||
            (manifest.Sequence == previous.Sequence && !payload.AsSpan().SequenceEqual(previousPayload)))
            throw new InvalidDataException("Rejected an older or conflicting RuCM manifest publication.");
    }

    public static PublicKey ImportPublicKey(byte[] pem) =>
        PublicKey.Import(SignatureAlgorithm.Ed25519, pem, KeyBlobFormat.PkixPublicKeyText);

    public static void RequireSeparateKeys(PublicKey manifestKey, PublicKey archiveKey)
    {
        if (manifestKey.Export(KeyBlobFormat.RawPublicKey).AsSpan()
            .SequenceEqual(archiveKey.Export(KeyBlobFormat.RawPublicKey)))
            throw new InvalidDataException("RuCM manifest and archive signing keys must be different.");
    }

    public static void VerifyArchive(EngineManifest manifest, byte[] archive, PublicKey key)
    {
        if (archive.Length != manifest.ArchiveSize ||
            !SHA256.HashData(archive).AsSpan().SequenceEqual(Convert.FromHexString(manifest.Sha256)) ||
            !SignatureAlgorithm.Ed25519.Verify(key, archive, Convert.FromHexString(manifest.ArchiveSignature)))
            throw new InvalidDataException("RuCM engine archive size, SHA-256 or signature is invalid.");
    }

    private static bool IsHex(string value, int length) =>
        value.Length == length && Regex.IsMatch(value, @"\A[0-9a-f]+\z");
}

internal sealed record ManifestEnvelope(byte[] Payload, byte[] Signature);

[JsonSerializable(typeof(ManifestEnvelope))]
[JsonSerializable(typeof(EngineManifest))]
internal partial class ManifestJsonContext : JsonSerializerContext;
