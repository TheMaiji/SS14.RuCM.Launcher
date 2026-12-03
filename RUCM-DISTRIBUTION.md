# RuCM Enhanced Engine

RuCM Launcher defaults to **Stable** on Windows x64 when connecting to
`ss14s://play.rumc.dev`. Under **Options → RuCM engine**, select **Experimental**
to use that channel or **Standard (official)** to use the normal SS14 engine.
Other servers and unsupported platforms use the normal SS14 engine. The
launcher uses the server's advertised engine version for game content,
official engine modules and network compatibility.

## Format and trust

The channel URLs are:

- `https://cdn.rumc.dev/engine/stable/manifest.json`
- `https://cdn.rumc.dev/engine/experimental/manifest.json`

Each URL serves one JSON object with two Base64 fields, `payload` and
`signature`. The signature is raw 64-byte Ed25519 over the exact decoded
payload bytes. The payload is UTF-8 JSON without a BOM. Verification uses
the original bytes without JSON reserialization. The launcher embeds the
manifest public key from `SS14.Launcher/rucm_manifest_key`. The existing
`SS14.Launcher/rucm_signing_key` verifies raw ZIP bytes. Keep the two private
keys offline.

The schema-1 payload contains `schemaVersion`, `channel`, `sequence`, `buildId`,
`compatibilityVersion`, `platform` (`win-x64`), `archiveUrl`, `archiveSize`,
`sha256`, `archiveSignature`, `publishedAt` and `expiresAt`. Publication numbers
are positive 64-bit integers. Hashes and archive signatures are lowercase hex.
Use UTC ISO 8601 timestamps and a validity window of at most 30 days.
A channel manifest names a single build and compatibility version.

The launcher obtains a fresh manifest for each connection and verifies its
signature, channel, time window, compatibility and CDN origin. HTTPS redirects
are rejected. The highest verified signed publication for each channel is
recorded atomically in the launcher profile, independently of archive cache
cleanup. It can reuse an identical publication. A lower publication number or
different signed payload at the same number fails. A first install has no local
publication history and accepts a valid, unexpired publication. Maintain
accurate clocks and use short manifest lifetimes.

During a transient CDN outage, the launcher can use the last accepted,
unexpired manifest and its cached archive. Invalid or expired manifests,
invalid certificates and damaged archives stop the Enhanced launch. The
user can explicitly select Standard. Use **Clear engines** to remove
a corrupt archive and allow a fresh download. Official archives are in
`engines`; Enhanced archives are in `rucm-engines`, keyed by SHA-256. The Loader
verifies the signature again before loading the archive.

## Prepare and verify a release

Build the CLI with .NET 10. On the offline signing machine, put OpenSSL on
PATH. Supply the original ZIP, its already-created raw Ed25519 signature,
the public keys from the launcher and the manifest private key in PEM form.
OpenSSL can prompt for the passphrase to an encrypted key.

```powershell
dotnet build RuCm.ManifestTool -c Release
$enginePub = 'SS14.Launcher/rucm_signing_key'
$manifestPub = 'SS14.Launcher/rucm_manifest_key'
$archive = 'C:/RuCM-Signing/Robust.Client_win-x64.zip'
$signature = 'C:/RuCM-Signing/engine.sig'
$manifestKey = 'C:/OfflineKeys/manifest-private.pem'
dotnet run --no-build -c Release --project RuCm.ManifestTool -- create stable 1 297.0.1-rucm.1 297.0.1 7 $archive $signature $enginePub $manifestKey $manifestPub stable-1.json
dotnet run --no-build -c Release --project RuCm.ManifestTool -- verify stable stable-1.json $archive $enginePub $manifestPub
```

Use the next unpublished sequence for the chosen channel. The CLI writes
`/engine/packages/<sha256>.zip` into the signed payload. The example sequence
is for the first publication in a new channel.

## Stage and publish

Copy only the signed container and verified archive from the signing
machine. Stage into a local directory containing the current published
manifest, if any, so the CLI can check the previous publication number.

```powershell
dotnet run --no-build -c Release --project RuCm.ManifestTool -- publish stable stable-1.json $archive $enginePub $manifestPub ./bin/cdn-stage/engine
```

The CLI verifies both signatures, checks the publication number, writes or
verifies the immutable ZIP and atomically replaces the local channel manifest
last. Run a single publishing job per CDN origin. For a remote origin, upload
and verify the archive at its final URL first. Then atomically replace the
manifest object with a conditional write against the previous version or
ETag. Give manifest responses a short cache lifetime or require revalidation.
Keep immutable archives available for rollback. Production upload is a
separate, approved step.

For a managed rollback, sign a new manifest using the previous archive and
build ID, a higher sequence number and a new validity window. Publish it
using the same procedure. Renew an expiring manifest with a higher sequence
even when the ZIP is unchanged.

## Verification

```powershell
dotnet build SS14.Launcher.sln -c Release -p:FullRelease=True
dotnet test SS14.Launcher.sln -c Release --no-build -p:FullRelease=True
```

The tests exercise the real update service with a simulated CDN and two
separate test keys. They cover automatic updates, cache reuse, independent
channels, compatibility, signatures, expiry, rollback and partial failures.
For acceptance on staging, additionally install and connect with a previously
built launcher, publish a second signed build, then reconnect with that same
launcher and check both publication and build ID in the log. Repeat in
Standard mode to verify the official engine path.
