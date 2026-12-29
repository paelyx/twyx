#requires -Version 7.3
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $Version,
    [ValidateSet('win-x64', 'win-arm64', IgnoreCase = $false)]
    [string[]] $Runtime = @('win-x64', 'win-arm64'),
    [Parameter(Mandatory)][string] $OutputDirectory,
    [switch] $RequireNative
)

$ErrorActionPreference = 'Stop'
$Version = & "$PSScriptRoot/get-release-version.ps1" -Value $Version
$root = Split-Path $PSScriptRoot
$project = Join-Path $root 'src/Paelyx.Twyx.Host'
$guide = Join-Path $root 'packaging/portable/AGENTS.md'
$example = Join-Path $project 'settings.json'
$output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
if (Test-Path -LiteralPath $output) {
    if (!(Test-Path -LiteralPath $output -PathType Container) -or (Get-ChildItem -LiteralPath $output -Force)) {
        throw 'Choose a new or empty output directory.'
    }
}
[void][IO.Directory]::CreateDirectory($output)

function Assert-TwyxVersion([string] $Executable, [string] $Workspace) {
    $start = [Diagnostics.ProcessStartInfo]::new($Executable, '--version')
    $start.WorkingDirectory = $Workspace
    $start.Environment['TWYX_CONFIG_DIR'] = Join-Path $Workspace 'unused'
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $start.UseShellExecute = $false
    $process = [Diagnostics.Process]::Start($start)
    try {
        $stdout = $process.StandardOutput.ReadToEndAsync()
        $stderr = $process.StandardError.ReadToEndAsync()
        if (!$process.WaitForExit(30000)) {
            $process.Kill($true)
            $process.WaitForExit()
            throw "Timed out checking $Executable"
        }
        if ($process.ExitCode -ne 0 -or $stdout.Result -cne "twyx $Version`r`n" -or $stderr.Result) {
            throw "Version check failed for $Executable. $($stdout.Result) $($stderr.Result)"
        }
        if ([IO.File]::Exists((Join-Path (Split-Path $Executable) 'settings.json')) -or
            [IO.Directory]::Exists($start.Environment['TWYX_CONFIG_DIR'])) {
            throw '--version modified settings.'
        }
        Write-Host "$Executable passed --version"
    } finally {
        $process.Dispose()
    }
}

function Assert-TwyxArchitecture([string] $Executable, [string] $Rid) {
    $reader = [IO.BinaryReader]::new([IO.File]::OpenRead($Executable))
    try {
        $reader.BaseStream.Position = 0x3c
        $reader.BaseStream.Position = $reader.ReadInt32()
        $machine = if ($Rid -eq 'win-arm64') { 0xaa64 } else { 0x8664 }
        if ($reader.ReadUInt32() -ne 0x4550 -or $reader.ReadUInt16() -ne $machine) {
            throw "Expected a $Rid PE binary."
        }
    } finally {
        $reader.Dispose()
    }
}

function Assert-TwyxCopy([string] $Source, [string] $Copy) {
    if ((Get-FileHash -LiteralPath $Source).Hash -ne (Get-FileHash -LiteralPath $Copy).Hash) {
        throw "Unexpected content in $Copy"
    }
}

foreach ($rid in $Runtime) {
    $native = $IsWindows -and "win-$([Runtime.InteropServices.RuntimeInformation]::OSArchitecture)" -eq $rid
    if (!$native -and $RequireNative) { throw "A native $rid runner is required." }
    $temp = [IO.Directory]::CreateTempSubdirectory('twyx-publish-')
    try {
        $work = $temp.FullName
        $publish = Join-Path $work 'publish'
        $single = [IO.Directory]::CreateDirectory((Join-Path $work 'standalone')).FullName
        $portable = [IO.Directory]::CreateDirectory((Join-Path $work 'portable-files')).FullName
        $extracted = Join-Path $work 'extracted'
        $exe = Join-Path $single "twyx-$rid.exe"
        $zip = Join-Path $work "twyx-$rid-portable.zip"

        dotnet publish $project -c Release -r $rid --self-contained true -o $publish `
            --artifacts-path (Join-Path $work 'build') "-p:Version=$Version" `
            -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
            -p:DebugType=embedded -p:PublishTrimmed=false -p:PublishAot=false
        if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed for $rid." }
        Copy-Item -LiteralPath (Join-Path $publish 'Paelyx.Twyx.Host.exe') -Destination $exe
        Assert-TwyxArchitecture $exe $rid
        if ($native) { Assert-TwyxVersion $exe $work }
        else { Write-Warning "PE checked. Native smoke tests still required for $rid." }

        Copy-Item -LiteralPath $exe -Destination (Join-Path $portable 'twyx.exe')
        Copy-Item -LiteralPath $guide -Destination $portable
        Copy-Item -LiteralPath $example -Destination (Join-Path $portable 'settings.example.json')
        [IO.File]::WriteAllBytes((Join-Path $portable 'portable'), [byte[]]::new(0))
        [IO.Compression.ZipFile]::CreateFromDirectory($portable, $zip)
        $archive = [IO.Compression.ZipFile]::OpenRead($zip)
        try {
            $entries = @('twyx.exe', 'portable', 'settings.example.json', 'AGENTS.md')
            if (Compare-Object $entries $archive.Entries.FullName -CaseSensitive) {
                throw "Unexpected entries in $zip."
            }
            if ($archive.GetEntry('portable').Length -ne 0 -or !$archive.GetEntry('AGENTS.md').Length) {
                throw "Invalid portable marker or guide in $zip."
            }
        } finally {
            $archive.Dispose()
        }
        [IO.Compression.ZipFile]::ExtractToDirectory($zip, $extracted)
        $portableExe = Join-Path $extracted 'twyx.exe'
        Assert-TwyxCopy $exe $portableExe
        Assert-TwyxCopy $guide (Join-Path $extracted 'AGENTS.md')
        Assert-TwyxCopy $example (Join-Path $extracted 'settings.example.json')
        if ($native) { Assert-TwyxVersion $portableExe $work }

        $settings = Join-Path $extracted 'settings.json'
        [IO.File]::WriteAllText($settings, '{"schemaVersion":1,"ui":{"showKeyHints":false}}')
        $original = (Get-FileHash -LiteralPath $settings).Hash
        [IO.Compression.ZipFile]::ExtractToDirectory($zip, $extracted, $true)
        if ((Get-FileHash -LiteralPath $settings).Hash -ne $original) { throw 'Upgrade changed user settings.' }
        Copy-Item -LiteralPath $exe, $zip -Destination $output
    } finally {
        $temp.Delete($true)
    }
}

& "$PSScriptRoot/verify-assets.ps1" -Directory $output -Runtime $Runtime -WriteManifest
& "$PSScriptRoot/verify-assets.ps1" -Directory $output -Runtime $Runtime
