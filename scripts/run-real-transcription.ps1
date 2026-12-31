[CmdletBinding()]
param([switch]$Npu, [switch]$Gpu, [string]$ModelId, [switch]$Silence, [string]$Audio, [string]$Expect)

if ($Npu -and $Gpu) {
    throw "Choose either -Gpu or -Npu."
}

$repositoryRoot = Split-Path -Parent $PSScriptRoot

if ($ModelId -like 'tinyasr-*') {
    if ($Npu -or $Gpu) { throw "TinyASR runs on CPU." }
    # Shruti.Transcription.TinyAsr builds its native library during dotnet build.
}
elseif ($Npu) {
    & "$PSScriptRoot\build-openvino-genai.ps1" -Configuration Release
}
else {
    & "$PSScriptRoot\build-whispercpp.ps1" -Configuration Release
}
if ($ModelId -notlike 'tinyasr-*' -and $LASTEXITCODE -ne 0) {
    exit $LASTEXITCODE
}

$projectPath = "$repositoryRoot\tools\Shruti.RealIntegration\Shruti.RealIntegration.csproj"
dotnet build $projectPath --configuration Release -p:Platform=x64
if ($LASTEXITCODE -ne 0) {
    exit $LASTEXITCODE
}

$integrationAssembly = "$repositoryRoot\tools\Shruti.RealIntegration\bin\x64\Release\net8.0\Shruti.RealIntegration.dll"
$integrationArguments = @()
if ($Npu) {
    $integrationArguments += "--npu"
}
elseif ($Gpu) {
    $integrationArguments += "--gpu"
}
if (-not [string]::IsNullOrWhiteSpace($ModelId)) {
    $integrationArguments += @("--model", $ModelId)
}
if ($Silence) {
    $integrationArguments += "--silence"
}
if ($Audio) { $integrationArguments += @("--audio", $Audio) }
if ($Expect) { $integrationArguments += @("--expect", $Expect) }
& dotnet $integrationAssembly @integrationArguments

if ($LASTEXITCODE -ne 0) {
    exit $LASTEXITCODE
}
