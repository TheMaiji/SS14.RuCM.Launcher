# RuCM engine distribution

The server advertises the standard engine version `297.0.1`. The official
launcher resolves it normally. RuCM Launcher can select the signed Windows x64
build `297.0.1-rucm.1` locally for a trusted server. Server metadata, build
arguments, game protocol and official SS14 authentication follow the regular
connection path. Official modules are resolved against the advertised
compatibility version and use the official signing key.

## Choose a trusted server and engine

Set `RUCM_TRUSTED_SERVER` to the exact server address used to connect. Use
`ss14s://` for remote servers. For local testing, an `ss14://` loopback address
is also supported. The URL that served the server information must match the
configured endpoint. An unset or mismatched trusted address, an unsupported
platform, or a different compatibility version uses the standard engine.

Set `RUCM_ENGINE_MODE` to `standard` to use the official engine even on the
trusted server. Set it to `enhanced` or unset it to enable automatic selection.
Launch RuCM Launcher from the configured environment. Close any running
instance before switching so it picks up the new settings.

RuCM stores its settings and logs under `%APPDATA%\RuCM\launcher` on Windows.
The `engines` directory stores official archives and `rucm-engines` stores
RuCM archives under their separate build IDs. The content database in
`%LOCALAPPDATA%\RuCM\launcher` uses the original server engine version.

## Local Windows x64 test

Use .NET 10 x64 and run these commands from the launcher repository:

```powershell
git submodule update --init
$env:RUCM_TRUSTED_SERVER = 'ss14://localhost:1212'
$env:RUCM_ENGINE_MODE = 'enhanced'
$env:RUCM_ENGINE_ARCHIVE = 'C:\Repos\RussianCM\RobustToolbox\release\Robust.Client_win-x64.zip'
dotnet test SS14.Launcher.Tests -c Release -p:FullRelease=True
dotnet publish SS14.Launcher -c Release -r win-x64 --self-contained false -p:FullRelease=True -o bin/rucm-local
dotnet publish SS14.Loader -c Release -r win-x64 --self-contained false -p:FullRelease=True -o bin/rucm-local/loader
& .\bin\rucm-local\SS14.Launcher.exe $env:RUCM_TRUSTED_SERVER
```

For the connection test, start a test server with matching game content and
`297.0.1` in its existing build metadata. Connect with the official launcher,
then with RuCM Launcher in Enhanced mode, then with RuCM Launcher in Standard
mode. Check the RuCM launcher log for the actual Loader build ID and compare
the results for the same server and published content.

The signed fixture checks installation, reuse and rejection of a modified
cached ZIP. The launcher verifies the size, SHA-256 and Ed25519 signature
before caching; the Loader independently checks the signature before loading
assemblies. Use RuCM's clear engine cache action to retry a corrupt download.

## Stage on an HTTPS CDN

Host the exact verified ZIP at an immutable, versioned HTTPS URL. Set
`RUCM_ENGINE_URL` to that URL in the launcher environment and unset
`RUCM_ENGINE_ARCHIVE` for CDN testing. Each new engine package needs a new
build ID and matching pinned metadata. Keep the signing key offline. Verify
both engine modes against the same server before publishing a build.
