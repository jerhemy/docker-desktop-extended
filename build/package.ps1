<#
.SYNOPSIS
    Publishes the desktop app as a self-contained build and packs it for release.

.DESCRIPTION
    For each runtime identifier, runs `dotnet publish` and writes one archive to the output folder:
      win-*    DockerDesktopExtended-<version>-<rid>.zip
      linux-*  DockerDesktopExtended-<version>-<rid>.tar.gz
      osx-*    DockerDesktopExtended-<version>-<rid>.zip holding "Docker Desktop Extended.app"
    macOS bundles have to be built on macOS, which is where they get signed (ad hoc).

.EXAMPLE
    ./build/package.ps1 -Version 1.2.3 -Runtime win-x64, win-arm64
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string] $Version,

    [Parameter(Mandatory)]
    [string[]] $Runtime,

    [string] $OutputDir = 'dist'
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'src/DockerDesktopExtended.App/DockerDesktopExtended.App.csproj'
$outDir = [IO.Path]::GetFullPath((Join-Path $root $OutputDir))
$stagingRoot = Join-Path $root 'artifacts/package'

$productName = 'Docker Desktop Extended'
$archiveName = 'DockerDesktopExtended'
$executable = 'DockerDesktopExtended.App'
$bundleId = 'io.github.jerhemy.dockerdesktopextended'

$onMac = [Runtime.InteropServices.RuntimeInformation]::IsOSPlatform([Runtime.InteropServices.OSPlatform]::OSX)

function Invoke-Native {
    param([string] $File, [string[]] $Arguments)
    & $File @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$File exited with code $LASTEXITCODE" }
}

function Write-InfoPlist {
    param([string] $Path)
    # CFBundleShortVersionString must be plain numbers, so drop any prerelease or build suffix.
    $shortVersion = ($Version -split '[-+]')[0]
    $plist = @"
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
    <key>CFBundleName</key>
    <string>$productName</string>
    <key>CFBundleDisplayName</key>
    <string>$productName</string>
    <key>CFBundleIdentifier</key>
    <string>$bundleId</string>
    <key>CFBundleExecutable</key>
    <string>$executable</string>
    <key>CFBundlePackageType</key>
    <string>APPL</string>
    <key>CFBundleShortVersionString</key>
    <string>$shortVersion</string>
    <key>CFBundleVersion</key>
    <string>$Version</string>
    <key>LSMinimumSystemVersion</key>
    <string>12.0</string>
    <key>NSHighResolutionCapable</key>
    <true/>
</dict>
</plist>
"@
    [IO.File]::WriteAllText($Path, $plist)
}

New-Item -ItemType Directory -Force $outDir | Out-Null

foreach ($rid in $Runtime) {
    if ($rid -like 'osx-*' -and -not $onMac) {
        throw "macOS packages ($rid) must be built on macOS so the bundle can be signed."
    }

    $baseName = "$archiveName-$Version-$rid"
    $staging = Join-Path $stagingRoot $baseName
    if (Test-Path $staging) { Remove-Item -Recurse -Force $staging }

    $publishDir = if ($rid -like 'osx-*') {
        Join-Path $staging "$productName.app/Contents/MacOS"
    } else {
        $staging
    }

    Write-Host "Publishing $rid ($Version)"
    Invoke-Native dotnet @(
        'publish', $project,
        '--configuration', 'Release',
        '--runtime', $rid,
        '--self-contained',
        '--output', $publishDir,
        '-p:PublishSingleFile=true',
        '-p:IncludeNativeLibrariesForSelfExtract=true',
        '-p:DebugType=None',
        "-p:Version=$Version"
    )
    # Some native packages (SkiaSharp, HarfBuzzSharp) ship their own symbols; users don't need them.
    Get-ChildItem $publishDir -Filter *.pdb | Remove-Item -Force

    switch -Wildcard ($rid) {
        'win-*' {
            $archive = Join-Path $outDir "$baseName.zip"
            if (Test-Path $archive) { Remove-Item -Force $archive }
            Compress-Archive -Path $staging -DestinationPath $archive
        }
        'linux-*' {
            $archive = Join-Path $outDir "$baseName.tar.gz"
            Invoke-Native tar @('-czf', $archive, '-C', $stagingRoot, $baseName)
        }
        'osx-*' {
            $bundle = Join-Path $staging "$productName.app"
            New-Item -ItemType Directory -Force (Join-Path $bundle 'Contents/Resources') | Out-Null
            Write-InfoPlist (Join-Path $bundle 'Contents/Info.plist')
            Invoke-Native codesign @('--force', '--deep', '--sign', '-', $bundle)

            $archive = Join-Path $outDir "$baseName.zip"
            if (Test-Path $archive) { Remove-Item -Force $archive }
            Invoke-Native ditto @('-c', '-k', '--sequesterRsrc', '--keepParent', $bundle, $archive)
        }
        default { throw "Don't know how to package runtime '$rid'." }
    }

    Write-Host "Wrote $archive"
}
