[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
# crates.io 0.1.0 predates the Apache license. Build the exact C API and license together.
$targets = Join-Path (Split-Path $PSScriptRoot -Parent) 'src\Shruti.Transcription.TinyAsr\TinyAsr.Runtime.targets'
$revision = ([xml](Get-Content -LiteralPath $targets -Raw)).Project.PropertyGroup.TinyAsrRevision
if ($revision -notmatch '^[a-f0-9]{40}$') { throw 'Missing TinyASR source revision.' }
$root = Join-Path (Split-Path $PSScriptRoot -Parent) 'artifacts\tinyasr'
$source = Join-Path $root "src-$revision"
$runtime = Join-Path $root $revision
$dll = Join-Path $runtime 'tinyasr.dll'
$license = Join-Path $runtime 'tinyasr-LICENSE.txt'
if ((Test-Path -LiteralPath $dll) -and (Test-Path -LiteralPath $license)) { return }

function Invoke-TinyAsrGit {
    & git -C $source @args
    if ($LASTEXITCODE -ne 0) { throw 'Could not fetch pinned TinyASR source.' }
}

New-Item -ItemType Directory -Force -Path $runtime | Out-Null
# Only fetch the dependency-free Rust source. Speech packs are downloaded by the app.
if (!(Test-Path -LiteralPath (Join-Path $source '.git'))) {
    & git clone --no-checkout --depth=1 --filter=blob:none https://github.com/dkaraush/tinyasr.git $source
    if ($LASTEXITCODE -ne 0) { throw 'Could not clone TinyASR.' }
}
Invoke-TinyAsrGit sparse-checkout set --no-cone /Cargo.toml /LICENSE /src/ /include/
if ((Invoke-TinyAsrGit rev-parse HEAD) -ne $revision) {
    Invoke-TinyAsrGit fetch --depth=1 origin $revision
}
Invoke-TinyAsrGit checkout --detach $revision
& cargo rustc --manifest-path (Join-Path $source 'Cargo.toml') --release --offline --target x86_64-pc-windows-msvc --features c-api --crate-type cdylib --target-dir (Join-Path $source 'target')
if ($LASTEXITCODE -ne 0) { throw 'TinyASR build failed. Install stable Rust with the x64 MSVC target.' }
Copy-Item -LiteralPath (Join-Path $source 'target\x86_64-pc-windows-msvc\release\tinyasr.dll') -Destination $dll -Force
Copy-Item -LiteralPath (Join-Path $source 'LICENSE') -Destination $license -Force
