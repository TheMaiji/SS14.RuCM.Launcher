# RuCM engine distribution

Compatibility servers advertise the usual engine version, such as
`297.0.1`. The launcher resolves that version through the official
Robust manifest. An Enhanced server must advertise `297.0.1-rucm.1`
in its SS14 build metadata. This version selects the signed RuCM Windows x64
archive. Official modules still resolve against `297.0.1` and use the
official module signing key. SS14 account sign-in uses the official auth service.

RuCM stores launcher settings, logs and engine archives under
`%APPDATA%\RuCM\launcher` and its content database under
`%LOCALAPPDATA%\RuCM\launcher` on Windows.

## Test with the signed Windows archive

From the repository root in PowerShell, using the .NET 10 SDK:

```powershell
git submodule update --init
$env:RUCM_ENGINE_ARCHIVE = 'C:\Repos\RussianCM\RobustToolbox\release\Robust.Client_win-x64.zip'
dotnet test SS14.Launcher.Tests -c Release -p:FullRelease=True
```

The fixture checks installation, cache reuse, and rejection of a modified
cached ZIP. The archive itself is supplied locally. The launcher only adds it
to the cache after verifying its size, SHA-256 and Ed25519 signature. The
Loader verifies the archive again before loading assemblies from it.

## Build a local Windows x64 launcher

These commands create a framework-dependent staging folder. The test machine
needs the .NET 10 x64 runtime. Start the launcher from the same shell so it
inherits the local archive path.

```powershell
dotnet publish SS14.Launcher -c Release -r win-x64 --self-contained false -p:FullRelease=True -o bin/rucm-local
dotnet publish SS14.Loader -c Release -r win-x64 --self-contained false -p:FullRelease=True -o bin/rucm-local/loader
& .\bin\rucm-local\SS14.Launcher.exe 'ss14://localhost:1212'
```

Use a local SS14 server that serves the matching game content and advertises
the Enhanced engine version. To force a fresh archive fetch after a failed
check, clear the engine cache in RuCM settings.

## Stage on an HTTPS CDN

Host the exact verified ZIP at an immutable, versioned HTTPS URL. Set
`RUCM_ENGINE_URL` to that URL in the launcher process environment
and unset `RUCM_ENGINE_ARCHIVE` for CDN testing. The client pins the first
package's file size, SHA-256, signature and RuCM public key. Each new engine
package needs a new version and updated pinned metadata. Keep the signing key
offline. Use the local and HTTPS paths to verify a game connection before
publishing any launcher or engine build.
