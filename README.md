# Shruti

[![Shruti CI](https://github.com/divyangchauhan/Shruti/actions/workflows/windows-ci.yml/badge.svg)](https://github.com/divyangchauhan/Shruti/actions/workflows/windows-ci.yml)

[Download Shruti from the Microsoft Store](https://apps.microsoft.com/detail/9N39R62TTCPS)

Shruti is a Windows-native, local-first dictation app. Trigger dictation, speak, and have the finalized transcript inserted into the app that was focused before recording began.

Shruti uses WinUI 3 and WASAPI microphone capture. Telegram TinyASR English is the default speech model for new Windows users. Local dictation needs no account or hosted transcription service.

## Status

Shruti is available on the Microsoft Store and remains under active development. It supports:

- Microphone capture with an audio level meter.
- Local transcription with TinyASR, Whisper, OpenVINO or CrispASR.
- Auto-insert, preview-before-insert, and copy-only dictation modes.
- Direct text insertion with clipboard fallback when direct insertion is unavailable.
- A default `Ctrl+Win+Space` hold-to-dictate shortcut, tray control, and a floating dictation bar. Settings can show the bar on one selected monitor or all monitors. Closing the main window keeps Shruti running in the Windows notification area. Launching Shruti again restores the running instance. By default, clicking the tray icon opens Settings. Choose **Settings > Appearance > Tray icon left-click** to start or stop dictation with a click instead. Right-click for the tray menu or **Exit Shruti**.
- Local transcription history with search, original/final text, and deletion controls. Pending previews appear on Transcriptions.
- Insights based on your saved history, a personal Dictionary, and spoken Snippets that expand to saved text.
- Local transcript formatting and optional AI cleanup. On the Models page under Dictation cleanup, choose Qwen3.5-2B or Utter Mini 1B, download it, then choose Set active. You can keep both installed and switch between them. Transcription and cleanup run on your computer.
- Local model download, verification, import, and removal primitives.
- System, light, and dark theme preferences.

Text is shown or inserted only after transcription finishes. Empty results and non-speech markers such as `[BLANK_AUDIO]` insert nothing and leave the clipboard unchanged.

## Install

1. [Get Shruti from the Microsoft Store](https://apps.microsoft.com/detail/9N39R62TTCPS).
2. Open Shruti and check your microphone. Setup preselects **TinyASR English**. Choose **Download and use** for the 35.3 MB download, or select another speech model.
3. Focus an editable field in another app and use the dictation shortcut or floating microphone control to start dictating.

Internet access is needed to download models. After download, transcription runs locally.

TinyASR runs on your CPU. For Hindi or Gujarati, choose **Show all models** during setup or open **Models** later. Each pack includes the voice detector. Select the language you want before you record. Shruti keeps your saved model when you update.

## How It Works

1. Start dictation with a configured shortcut, the tray, or the floating microphone control.
2. Shruti captures the current foreground target before recording.
3. Audio is normalized to 16 kHz mono PCM and transcribed locally.
4. The floating pill shows audio levels while recording, then animated dots during processing.
5. On stop, Shruti finalizes the transcript and inserts it, opens a preview, or copies it according to the selected mode.

If the maximum recording duration is reached, Shruti stops capture and finalizes the audio already recorded instead of discarding the dictation.

## Requirements

- Windows 10 version 2004, build 19041 or later, 64-bit.
- A microphone.
- Internet access for installation and model downloads.

GPU and NPU processing depend on the selected model, hardware, and drivers. CPU processing is available without a dedicated GPU or NPU.

### Build requirements

To build from source, also install:

- .NET 8 SDK.
- Visual Studio 2022 Build Tools with the Desktop development with C++ workload and a Windows SDK.
- CMake 3.21 or later.
- Git.
- Stable Rust with Cargo and the `x86_64-pc-windows-msvc` target. The first Windows build fetches the pinned [TinyASR source](https://github.com/dkaraush/tinyasr/tree/c2e03f26442ab2e4b9e14c3919a85eede2f86d84) and builds its C API. The packaged app runs without Rust.

The Windows build targets `x64`.

## Build And Test

From PowerShell at the repository root:

```powershell
.\scripts\format.ps1 -Verify
.\scripts\lint.ps1
dotnet test tests\Shruti.Tests\Shruti.Tests.csproj --configuration Debug -p:Platform=x64
.\scripts\build.ps1
```

`lint.ps1` verifies formatting and builds the solution with warnings treated as errors. For Windows changes, GitHub Actions also runs the test matrix, a clean native `whisper.cpp` build, and unsigned MSIX packaging.

### Run tasks through Nx

Install Node.js 24 LTS and run `npm ci` from the repository root. On Windows, the Nx tasks call the same PowerShell build tools and .NET test suite:

```powershell
npx nx run windows:lint
npx nx run windows:test
npx nx run windows:build
npx nx run windows:package
```

Run `npx nx run training-worker:test` on Windows or Linux to test the Cloudflare Worker. To see which projects a change affects, run `npx nx show projects --affected --base=origin/main -t test`. GitHub Actions uses that selection to run Windows, Android, and Worker checks independently. The [Android dictation app](apps/android/README.md) and [LAN speech-server scaffold](services/speech-server/README.md) have separate build configuration.

## Run A Local Transcription Smoke Test

The real integration command builds the release native shim, downloads the verified tiny English model and a pinned speech fixture on first run, then checks the final local transcript:

```powershell
.\scripts\run-real-transcription.ps1
```

To exercise the installed NPU with the OpenVINO INT8 model:

```powershell
.\scripts\run-real-transcription.ps1 -Npu
```

To check TinyASR on CPU, run the English speech and silence tests. For Hindi or Gujarati, supply a mono 16 kHz PCM16 WAV and a phrase it contains.

```powershell
.\scripts\run-real-transcription.ps1 -ModelId tinyasr-en
.\scripts\run-real-transcription.ps1 -ModelId tinyasr-en -Silence
.\scripts\run-real-transcription.ps1 -ModelId tinyasr-hi -Audio .\hindi.wav -Expect 'कुछ'
.\scripts\run-real-transcription.ps1 -ModelId tinyasr-gu -Audio .\gujarati.wav -Expect 'ઓક્સિજન'
```

All 14 Windows speech models can process audio while you dictate. Shruti inserts the text once, when you stop. Short dictations and slow models can still leave work after you release the shortcut.

TinyASR and Qwen3-ASR can stream audio directly. With vocabulary hints, Qwen transcribes phrases at pauses and retries the full recording after 28 seconds without a safe break.

Whisper, OpenVINO, Cohere and Granite look for a pause after six seconds. If you speak for 18 seconds without a break, Shruti includes the last three seconds in the next chunk. It joins the chunks only when the end of the first matches the start of the second in exactly one way and the second adds new words.

If Shruti detects speech but the stream fails, returns no text or has an uncertain join, it retries the full recording once with the same model. This can take longer after you release the shortcut. If the retry still returns no text, Shruti reports a recognition error and inserts nothing.

Use `-Stream` to replay a speech sample at speaking speed and measure the recognition time left after the last packet.

```powershell
.\scripts\run-real-transcription.ps1 -ModelId tinyasr-en -Stream
.\scripts\run-real-transcription.ps1 -ModelId qwen3-asr-1.7b-q4k -Gpu -Stream
.\scripts\run-real-transcription.ps1 -ModelId whisper-base-en -Stream
.\scripts\run-real-transcription.ps1 -ModelId openvino-whisper-base-int8 -Npu -Stream
.\scripts\run-real-transcription.ps1 -ModelId cohere-transcribe-2-nano-q8 -Gpu -Stream
.\scripts\run-real-transcription.ps1 -ModelId granite-speech-4.1-2b-q4k -Gpu -Stream
```

Model files and integration data live under `%USERPROFILE%\.shruti` by default. Set `SHRUTI_DATA_DIR` to isolate a test run.

## Run The Windows App

Build the native runtimes, then start the WinUI project:

```powershell
.\scripts\build.ps1 -Configuration Debug
dotnet run --project src\Shruti.App.WinUI\Shruti.App.WinUI.csproj --configuration Debug -p:Platform=x64
```

The default build includes CPU, Vulkan GPU, and OpenVINO CPU/GPU/NPU runtimes. The app probes the current machine and disables a compute choice when the selected model or hardware cannot use it. No feature flag is required for the normal build.

The Vulkan SDK, including `glslc`, is required to produce the default GPU-enabled `whisper.cpp` runtime. The build uses a short GPU build directory per checkout to avoid Windows path-length failures in the upstream Vulkan shader generator, then stages `shruti_whisper.dll` for the app and package scripts.

For an explicit native-only rebuild:

```powershell
.\scripts\build-whispercpp.ps1 -Configuration Debug
.\scripts\build-openvino-genai.ps1 -Configuration Debug
.\scripts\build-tinyasr.ps1
```

The Models page offers Whisper, OpenVINO, CrispASR and TinyASR. Shruti checks each file against the catalog hash before installing it under `%USERPROFILE%\.shruti\Models`.

## Repository Layout

- `src/Shruti.App.WinUI`: WinUI 3 application shell, tray integration, settings, and floating microphone control.
- `src/Shruti.Core`: dictation workflow, state machine, and platform-independent service contracts.
- `src/Shruti.Audio.Windows` and `src/Shruti.Platform.Windows`: WASAPI capture, triggers, focus restoration, insertion, and Windows integration.
- `src/Shruti.Transcription.*`: provider abstractions and adapters for `whisper.cpp`, OpenVINO GenAI, CrispASR and TinyASR.
- `src/Shruti.Models` and `src/Shruti.Storage`: local model lifecycle, settings, and persistence.
- `tests/Shruti.Tests`: unit and integration-style tests.
- `tools/Shruti.RealIntegration`: speech, silence and streaming checks for all Windows speech models.

## Documentation

- [Feature inventory](features.md)
- [Architecture](architecture.md)
- [Implementation roadmap](tasks.md)
- [Model catalog schema](docs/model-catalog.schema.json)
- [App compatibility matrix](docs/app-compatibility-matrix.md)
- [Manual QA checklist](docs/manual-qa-checklist.md)

## Contributing

Keep changes focused, preserve the separation between the core workflow and Windows/provider implementations, and run the commands in [Build And Test](#build-and-test) before opening a pull request.

## Privacy

Read the [privacy policy](PRIVACY.md) for data handling, anonymous daily usage
statistics, model downloads, clipboard use, deletion, and contact information.

Dictation runs locally. Official releases send at most one anonymous daily
`app_active` ping (no personal data or persistent IDs) through `t.divyang.dev`
to PostHog EU, which can be turned off in **Settings -> Dictation -> Anonymous
usage statistics**. In builds with training contributions enabled, open a saved
recording's transcript options to listen, correct the transcript, and share
that one sample. [Training service setup](services/training-worker/README.md)
