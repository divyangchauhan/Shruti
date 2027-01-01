[CmdletBinding()]
param([switch]$Npu, [switch]$Gpu, [string]$ModelId, [switch]$Silence, [string]$Audio, [string]$Expect, [switch]$Stream)

if ($Npu -and $Gpu) {
    throw "Choose either -Gpu or -Npu."
}

$repositoryRoot = Split-Path -Parent $PSScriptRoot

$ErrorActionPreference = 'Stop'
$isTiny = $ModelId -like 'tinyasr-*'
$isCrisp = $ModelId -match '^(qwen3-asr|cohere-transcribe|granite-speech)-'
$isOpenVino = $ModelId -like 'openvino-*' -or ($Npu -and [string]::IsNullOrWhiteSpace($ModelId))
if ($isTiny -and ($Npu -or $Gpu)) { throw "TinyASR runs on CPU." }
if ($Npu -and -not $isOpenVino) { throw "Choose an OpenVINO model for NPU." }

if ($isCrisp) { & "$PSScriptRoot\prepare-crispasr-runtime.ps1" }
if ($isOpenVino) { & "$PSScriptRoot\build-openvino-genai.ps1" -Configuration Release }
if ($Stream -and -not $isTiny) { & "$PSScriptRoot\prepare-speech-detection-model.ps1" }

# The Windows speech detector also uses shruti_whisper.dll for OpenVINO and CrispASR.
$needsDetector = $Stream -and -not $isTiny
$isWhisper = -not ($isTiny -or $isOpenVino -or $isCrisp)
$hasWhisper = Test-Path -LiteralPath "$repositoryRoot\artifacts\whispercpp-native\Release\shruti_whisper.dll"
if (($isWhisper -and -not $Stream) -or ($needsDetector -and -not $hasWhisper)) {
    & "$PSScriptRoot\build-whispercpp.ps1" -Configuration Release
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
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
if ($Stream) { $integrationArguments += "--stream" }
if ($Audio) { $integrationArguments += @("--audio", $Audio) }
if ($Expect) { $integrationArguments += @("--expect", $Expect) }
& dotnet $integrationAssembly @integrationArguments

if ($LASTEXITCODE -ne 0) {
    exit $LASTEXITCODE
}
