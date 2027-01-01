# Dictation and transcription

Dictation and transcription covers the floating dictation pill, the shortcut capture dialog in Settings -> Dictation, and proving end-to-end local speech recognition and silence rejection through the offline `whisper.cpp` and OpenVINO GenAI runtimes via `Shruti.RealIntegration`.

## Sub-features

- `dictation-floating-pill` renders the non-activating floating pill at the bottom center of the configured monitor after onboarding and expands on hover to show `Start dictation` and `Open settings`.
- `dictation-shortcut-dialog` opens `Change hold-to-dictate shortcut` from Settings -> Dictation (`ChangeHoldShortcutButton`), suspends active triggers while listening, and closes cleanly on `Cancel` without modifying `Settings\settings.json`.
- `transcription-local-cpu` runs the pinned `jfk.wav` speech fixture through the real `whisper.cpp` native shim in an isolated `SHRUTI_DATA_DIR` and verifies the final transcript contains `ask not` with zero partial live events.
- `transcription-silence-rejection` runs 3 seconds of 16 kHz PCM silence through the real local runtime and verifies the final transcript is empty (no hallucinated `[BLANK_AUDIO]` insertion).

## How to get to it (user POV)

- Hold `Ctrl+Win+Space` anywhere in Windows (or press the configured single-press global shortcut) to dictate into the focused app.
- Hover over the bottom-center floating dictation bar and click `Start dictation` (or `Open settings`).
- Open `Settings` -> `Dictation` (`DictationTab`) -> `Change` (`ChangeHoldShortcutButton`) to record a new hold-to-dictate shortcut.
- Run the local transcription integration smoke tool (`tools\Shruti.RealIntegration` via `control-shruti.ps1 transcribe-smoke`) to verify local speech models without using the microphone.

## Driving it with control-shruti

Preconditions:

- `$ctrl = ".\.agents\skills\verify-shruti\scripts\control-shruti.ps1"` and `$runId = "dictation-proof"`.
- Launch Shruti from the main-window baseline: `& $ctrl launch -RunId $runId -SkipOnboarding`.
- `& $ctrl doctor -RunId $runId` reports `healthy: true` and `floatingVisible: true`. For `transcribe-smoke`, ensure native runtimes are built (`.\scripts\build.ps1 -Configuration Release` or `.\scripts\build-whispercpp.ps1 -Configuration Release`).

- **Inspect floating dictation pill and hover expansion.** Hover the owned floating pill window and capture both UIA snapshot and screenshot. Run `& $ctrl hover -RunId $runId -Window Floating`, `& $ctrl snapshot -RunId $runId -Window Floating -OutputPath "artifacts\verify-shruti\$runId\01-floating-hover.uia.txt"`, and `& $ctrl screenshot -RunId $runId -Window Floating -OutputPath "artifacts\verify-shruti\$runId\01-floating-hover.png"`. When unobstructed by another Shruti instance's pill, the expanded pill exposes `Start dictation` and `Open settings`.
- **Open and cancel the shortcut capture dialog.** Open `Settings` (`DictationTab`), invoke `ChangeHoldShortcutButton`, capture the dialog, then cancel it. Run `& $ctrl invoke -RunId $runId -AutomationId SettingsNavButton`, `& $ctrl invoke -RunId $runId -AutomationId ChangeHoldShortcutButton`, `& $ctrl snapshot -RunId $runId -OutputPath "artifacts\verify-shruti\$runId\02-shortcut-dialog.uia.txt"`, `& $ctrl screenshot -RunId $runId -OutputPath "artifacts\verify-shruti\$runId\02-shortcut-dialog.png"`, and `& $ctrl invoke -RunId $runId -Name "Cancel" -ControlType Button`. The dialog shows `Change hold-to-dictate shortcut`, `Press your shortcut`, `Listening for keys…`, disabled `Save shortcut`, and `Cancel`; invoking `Cancel` dismisses the dialog without altering `Settings\settings.json`.
- **Run isolated real local transcription (speech fixture).** Run `Shruti.RealIntegration` against the isolated run data dir (downloads `ggml-tiny.en.bin` and `jfk.wav` into `<dataDir>` on first run). Run `& $ctrl transcribe-smoke -RunId $runId -Backend Cpu -OutputPath "artifacts\verify-shruti\$runId\03-transcribe-cpu.txt"`. Exit code is `0` and output contains `ask not`.
- **Run isolated real local transcription (silence rejection).** Verify silence produces an empty transcript. Run `& $ctrl transcribe-smoke -RunId $runId -Backend Cpu -Silence -OutputPath "artifacts\verify-shruti\$runId\04-transcribe-silence.txt"`. Exit code is `0` and output reads `Silence result: ''`.
- **Check streaming.** Add `-Stream` to the speech and silence commands. For example, run `& $ctrl transcribe-smoke -RunId $runId -Backend Cpu -ModelId whisper-base-en -Stream`. Check the phrase and the time left after the scheduled release. This measures recognition only. It excludes shortcut handling and text insertion.
- **Optional GPU/NPU backend check.** Pass `-Backend Gpu` (Vulkan `whisper.cpp`) or `-Backend Npu` (OpenVINO `whisper-base-int8`). Exit code is `0` and `Available devices:` lists the requested backend.
- **Proof and cleanup.** Confirm all snapshots, PNGs, and CLI transcript logs exist under `artifacts\verify-shruti\$runId\`, then run `& $ctrl cleanup -RunId $runId`.

## Gotchas

- If another Shruti instance (installed Store app or another worktree) is running alongside your verification instance (reported in `doctor`'s `warnings`), **do not** press global `Ctrl+Win+Space` — both processes install a low-level keyboard hook for the default hold shortcut and would both start recording.
- Because every running Shruti instance places its floating pill at the same bottom-center work-area coordinates and periodically re-asserts `HWND_TOPMOST`, another running Shruti instance's pill can intercept `WindowFromPoint` hover checks. `control-shruti.ps1 hover -Window Floating` raises the owned pill before moving the cursor; if another pill still steals hover (snapshot stays idle `40x8` DIPs / `80x16` px at 200% DPI with 1 element), report the co-running pill overlap honestly.
- `transcribe-smoke` builds and runs `tools\Shruti.RealIntegration` with `SHRUTI_DATA_DIR=<dataDir>`, which requires `shruti_whisper.dll` (or OpenVINO DLLs for `-Backend Npu`) staged under `artifacts\` and network access on first run to fetch the verified model and `jfk.wav`. Report any missing native runtime or offline precondition honestly rather than weakening the test.
- `FloatingMicWindow` shares the window title `Shruti dictation` with `MainWindow`; always pass `-Window Floating` to `control-shruti.ps1` so the helper selects the small pill window belonging to the owned PID.
