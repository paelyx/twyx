[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $Directory,
    [ValidateSet('win-x64', 'win-arm64')][string[]] $Runtime = @('win-x64', 'win-arm64'),
    [switch] $WriteManifest
)

$ErrorActionPreference = 'Stop'
$names = foreach ($rid in $Runtime) {
    "twyx-$rid.exe"
    "twyx-$rid-portable.zip"
}
$manifest = Join-Path $Directory 'SHA256SUMS.txt'
$expected = @($names) + 'SHA256SUMS.txt'
if ($WriteManifest) { $expected = @($names) }
$actual = @(Get-ChildItem -LiteralPath $Directory -Force | Select-Object -ExpandProperty Name)
if (Compare-Object $expected $actual -CaseSensitive) {
    throw "Unexpected asset set in $Directory. Found $actual. Expected $expected."
}

$lines = foreach ($name in $names) {
    $hash = (Get-FileHash -LiteralPath (Join-Path $Directory $name) -Algorithm SHA256).Hash
    "$($hash.ToLowerInvariant())  $name"
}
if ($WriteManifest) {
    Set-Content -LiteralPath $manifest -Value $lines -Encoding ascii
} elseif (($lines -join "`n") -cne ((Get-Content -LiteralPath $manifest) -join "`n")) {
    throw "Checksum mismatch in $Directory."
}
