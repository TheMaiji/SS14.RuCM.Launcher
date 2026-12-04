param(
    [Parameter(Mandatory)][string] $PackageZip,
    [Parameter(Mandatory)][string] $Version,
    [Parameter(Mandatory)][ValidateRange(1,[long]::MaxValue)][long] $Sequence,
    [Parameter(Mandatory)][string] $SigningKey,
    [Parameter(Mandatory)][string] $OpenSsl,
    [Parameter(Mandatory)][string] $OutputDirectory,
    [ValidateRange(1,30)][int] $ValidityDays = 7
)
$ErrorActionPreference = 'Stop'
$parsed = [version]::Parse($Version)
if ($parsed.Build -lt 0 -or $parsed.Revision -lt 0) { throw 'Use a four-part launcher version.' }
$package = Get-Item -LiteralPath $PackageZip
if ($package.Length -lt 1 -or $package.Length -gt 512MB) { throw 'Invalid launcher package size.' }
$launcherKey = (Resolve-Path -LiteralPath $SigningKey).Path
$opensslPath = (Resolve-Path -LiteralPath $OpenSsl).Path
$null = New-Item -ItemType Directory -Path $OutputDirectory -Force
$destination = (Resolve-Path -LiteralPath $OutputDirectory).Path
$manifestPath = Join-Path $destination 'manifest.json'
if (Test-Path -LiteralPath $manifestPath) { throw 'Use a new publication directory.' }

$hash = (Get-FileHash -LiteralPath $package.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
$archiveName = "$hash.zip"
$manifest = [ordered]@{
    Sequence = $Sequence
    Version = $parsed.ToString()
    Platform = 'win-x64'
    ExpiresAt = [DateTimeOffset]::UtcNow.AddDays($ValidityDays).ToString('O')
    Package = $archiveName
    Size = $package.Length
    Sha256 = $hash
}
$payload = [IO.Path]::GetTempFileName()
$signature = [IO.Path]::GetTempFileName()
try {
    [IO.File]::WriteAllText($payload, ($manifest | ConvertTo-Json -Compress))
    & $opensslPath dgst -sha256 -sign $launcherKey -out $signature $payload
    if ($LASTEXITCODE -ne 0) { throw 'Could not sign the launcher manifest.' }
    $envelope = @{
        payload = [Convert]::ToBase64String([IO.File]::ReadAllBytes($payload))
        signature = [Convert]::ToBase64String([IO.File]::ReadAllBytes($signature))
    }
    Copy-Item -LiteralPath $package.FullName -Destination (Join-Path $destination $archiveName)
    [IO.File]::WriteAllText($manifestPath, ($envelope | ConvertTo-Json -Compress))
} finally {
    Remove-Item -LiteralPath $payload,$signature
}
