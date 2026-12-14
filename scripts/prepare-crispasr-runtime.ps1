[CmdletBinding()]
param(
    [string] $Destination = (Join-Path (Split-Path $PSScriptRoot -Parent) 'artifacts\crispasr-runtime'),
    [ValidateSet('Vulkan', 'Cpu')]
    [string] $Backend = 'Vulkan'
)

$ErrorActionPreference = 'Stop'
$Destination = [IO.Path]::GetFullPath($Destination)
New-Item -ItemType Directory -Force -Path $Destination | Out-Null

$release = 'v0.8.59'
$archiveName = "crispasr-windows-x86_64-$($Backend.ToLowerInvariant()).zip"
$archivePath = Join-Path $Destination $archiveName
$expectedHash = if ($Backend -eq 'Vulkan') {
    '08C555326F17CEF477829241E02F81687072869EC77DB4F99964FEF4DAF93392'
} else {
    'E1E5ECB3E3BF11ABEDC8480A55238B98B39B2B9CF9CC60916DD550E4108A27DD'
}

if (-not (Test-Path -LiteralPath $archivePath) -or
    (Get-FileHash -LiteralPath $archivePath -Algorithm SHA256).Hash -ne $expectedHash) {
    $downloadPath = "$archivePath.download"
    $uri = "https://github.com/CrispStrobe/CrispASR/releases/download/$release/$archiveName"
    Remove-Item -LiteralPath $downloadPath -Force -ErrorAction SilentlyContinue
    Invoke-WebRequest -Uri $uri -OutFile $downloadPath -UseBasicParsing
    $actualHash = (Get-FileHash -LiteralPath $downloadPath -Algorithm SHA256).Hash
    if ($actualHash -ne $expectedHash) {
        Remove-Item -LiteralPath $downloadPath -Force -ErrorAction SilentlyContinue
        throw "CrispASR runtime checksum mismatch. Expected $expectedHash, got $actualHash."
    }

    Move-Item -LiteralPath $downloadPath -Destination $archivePath -Force
}

$extractRoot = Join-Path $Destination "$Backend-extract"
if (Test-Path -LiteralPath $extractRoot) {
    Remove-Item -LiteralPath $extractRoot -Recurse -Force
}

Expand-Archive -LiteralPath $archivePath -DestinationPath $extractRoot -Force

$nestedDir = Join-Path $extractRoot "crispasr-windows-x86_64-$($Backend.ToLowerInvariant())"
$sourceDir = if (Test-Path -LiteralPath $nestedDir) { $nestedDir } else { $extractRoot }

$runtimeDir = Join-Path $Destination $Backend
if (Test-Path -LiteralPath $runtimeDir) {
    Remove-Item -LiteralPath $runtimeDir -Recurse -Force
}

New-Item -ItemType Directory -Force -Path $runtimeDir | Out-Null
Get-ChildItem -LiteralPath $sourceDir -File |
    Where-Object { $_.Name -ne 'crispasr-quantize.exe' } |
    ForEach-Object { Copy-Item -LiteralPath $_.FullName -Destination $runtimeDir -Force }

Remove-Item -LiteralPath $extractRoot -Recurse -Force -ErrorAction SilentlyContinue

$executable = Join-Path $runtimeDir 'crispasr.exe'
if (-not (Test-Path -LiteralPath $executable)) {
    throw "Prepared CrispASR runtime is missing $executable."
}

Write-Output "Prepared pinned CrispASR $release ($Backend) runtime at $runtimeDir."
