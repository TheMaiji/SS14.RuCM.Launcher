param(
    [Parameter(Mandatory)][string] $OutputDirectory,
    [string] $InnoCompiler,
    [string] $UpdatePolicy,
    [version] $Version = "0.40.4.0",
    [ValidateRange(0,[long]::MaxValue)][long] $Sequence = 0
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$destination = [IO.Path]::GetFullPath($OutputDirectory)
if ($Version.Build -lt 0 -or $Version.Revision -lt 0) { throw "Use a four-part version." }
if (Test-Path -LiteralPath $destination) {
    throw 'Choose a new output directory.'
}
$null = New-Item -ItemType Directory -Path $destination
$payload = Join-Path $destination 'payload'
$hostOutput = Join-Path $destination 'host'
function Publish-Project($project, $output, $extra) {
    dotnet publish (Join-Path $root $project) -c Release -r win-x64 --self-contained true -m:1 --output $output "-p:Version=$Version" @extra
    if ($LASTEXITCODE -ne 0) { throw "Publish failed for $project" }
}

Publish-Project 'SS14.Launcher/SS14.Launcher.csproj' $payload @('-p:FullRelease=True')
Publish-Project 'SS14.Loader/SS14.Loader.csproj' (Join-Path $payload 'loader') @('-p:FullRelease=True')
$hostOptions = @('-p:PublishSingleFile=true','-p:IncludeNativeLibrariesForSelfExtract=true')
if ($UpdatePolicy) {
    $policyPath = (Resolve-Path -LiteralPath $UpdatePolicy).Path
    $hostOptions += "-p:SignalUpdatePolicy=$policyPath"
}
Publish-Project 'RuCm.LauncherHost/RuCm.LauncherHost.csproj' $hostOutput $hostOptions

(@{ Sequence = $Sequence; Version = $Version.ToString(); Directory = "v$Sequence" } | ConvertTo-Json -Compress) |
    Set-Content (Join-Path $destination 'current.json') -Encoding utf8NoBOM

if ($InnoCompiler) {
    $compilerPath = (Resolve-Path -LiteralPath $InnoCompiler).Path
    & $compilerPath "/DReleaseRoot=$destination" "/DSignalVersion=$Version" "/DSignalSequence=$Sequence" (Join-Path $PSScriptRoot 'Signal.iss')
    if ($LASTEXITCODE -ne 0) { throw 'Installer compilation failed.' }
}
