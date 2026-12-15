---
name: verify-shruti
description: "Drive and prove user-facing behavior of Shruti — the Windows WinUI 3 local-first dictation desktop app (History, Insights, Dictionary, Snippets, Models/Cloud API/Cleanup, tabbed Settings, floating dictation pill) and offline whisper.cpp/OpenVINO transcription runtime — in an isolated instance using Windows UI Automation and PrintWindow screenshots. Reach for this skill whenever verifying UI changes, onboarding, settings persistence, theme/layout updates, dictionary/snippets flows, model catalog/readiness behavior, or local transcription."
---

# Verify Shruti

Shruti is a Windows-native WinUI 3 desktop dictation app (`src\Shruti.App.WinUI`) with local speech-recognition runtimes (`whisper.cpp`, OpenVINO GenAI, CrispASR), optional cloud API providers and local dictation cleanup, and a secondary CLI transcription smoke harness (`tools\Shruti.RealIntegration`).

Verification runs use opt-in process and storage isolation (`SHRUTI_DATA_DIR` and `SHRUTI_INSTANCE_ID`) through `.agents\skills\verify-shruti\scripts\control-shruti.ps1`, so you can launch, drive, and tear down a repo build side-by-side with an installed Microsoft Store/MSIX Shruti instance or another worktree without touching `%LOCALAPPDATA%\Shruti` or closing the user's running app.

Read [`features/README.md`](./features/README.md) before driving a journey, then follow the matching feature recipe.

## Launch

### 1. Build the repo binary (when needed)

Build the WinUI desktop project for `x64`:

```powershell
dotnet build src\Shruti.App.WinUI\Shruti.App.WinUI.csproj --configuration Release -p:Platform=x64
```

To also build and stage the native `whisper.cpp` and OpenVINO GenAI DLLs (`shruti_whisper.dll`, `openvino_genai_c.dll`) into `artifacts\` so the build can run local transcription and hardware probing, run the repo build script once:

```powershell
.\scripts\build.ps1 -Configuration Release
```

### 2. Start an isolated instance

Every verification run creates a fresh disposable data directory under `%TEMP%\shruti-verify\<run-id>\data` and a unique single-instance mutex/pipe suffix `verify-<run-id>`.

Start from an **empty data directory** (opens the 6-step onboarding flow at `Dictate on your PC` / `Get started`):

```powershell
$ctrl = ".\.agents\skills\verify-shruti\scripts\control-shruti.ps1"
& $ctrl launch -RunId verify-01
```

Or start from the **main-window baseline** (seeds `Settings\settings.json` with `hasCompletedOnboarding: true` in the disposable data dir so Shruti opens directly to `History` and starts the floating dictation bar):

```powershell
$ctrl = ".\.agents\skills\verify-shruti\scripts\control-shruti.ps1"
& $ctrl launch -RunId verify-01 -SkipOnboarding
```

**Ready condition:** `launch` waits until the owned `Shruti.App.WinUI.exe` process remains alive (no early single-instance exit), its WinUI main window renders with width >= 400 px, and either `SetupWelcomeAction` (`Get started`, empty data dir) or `HistoryNavButton` (`-SkipOnboarding` / seeded settings) is visible in UI Automation. It redirects native stdout/stderr to `%TEMP%\shruti-verify\<run-id>\app-stdout.log` and `app-stderr.log`, writes session metadata to `%TEMP%\shruti-verify\<run-id>\session.json`, and prints pure JSON (`runId`, `pid`, `exePath`, `gitCommit`, `dataDir`, `instanceId`, `evidenceDir`, `whisperRuntime`, `openVinoRuntime`, `onboardingVisible`).

To prove persistence across an app restart while keeping the same isolated `dataDir`:

```powershell
& $ctrl restart -RunId verify-01
```

## Doctor

Run this read-only health check right after launch (and whenever anything looks off) before driving controls:

```powershell
& $ctrl doctor -RunId verify-01
```

Doctor checks:
- The recorded PID is alive, its executable path matches the repo binary (not a `WindowsApps` Store package), and its process start time matches `session.json`.
- The main window is visible and reachable through UI Automation (`uiaDescendants >= 5`).
- The isolated `SHRUTI_DATA_DIR` exists and reports whether `Settings\settings.json` has been written.
- Whether floating dictation bar window(s) are currently visible for this owned PID (`floatingVisible`, `floatingCount`).
- Whether `shruti_whisper.dll` and `openvino_genai_c.dll` are staged beside the launched binary.
- Whether another non-owned `Shruti.App.WinUI` instance is running alongside (warning not to send global push-to-talk shortcuts that both instances would receive).

Doctor exits `0` when `healthy: true` and `1` if any issue is found. Never drive an instance whose `doctor` report is unhealthy or whose PID was not started by your run.

## Drive

Drive Shruti exclusively through `control-shruti.ps1`, which targets the owned PID via Windows UI Automation (`UIAutomationClient`) and captures DPI-aware window screenshots via `PrintWindow(..., PW_RENDERFULLCONTENT = 2)`.

Prefer stable `AutomationId` values (`x:Name` in `MainWindow.xaml`) and accessible `AutomationProperties.Name` handles over coordinates or tab order:

| Action | Literal command |
| --- | --- |
| Inspect visible UIA tree | `& $ctrl snapshot -RunId verify-01` |
| Save UIA snapshot to proof file | `& $ctrl snapshot -RunId verify-01 -OutputPath artifacts\verify-shruti\verify-01\view.uia.txt` |
| Capture DPI-aware window screenshot | `& $ctrl screenshot -RunId verify-01 -OutputPath artifacts\verify-shruti\verify-01\view.png` |
| Capture floating pill screenshot | `& $ctrl screenshot -RunId verify-01 -Window Floating -OutputPath artifacts\verify-shruti\verify-01\pill.png` |
| Click/invoke a Button by AutomationId | `& $ctrl invoke -RunId verify-01 -AutomationId SettingsNavButton` |
| Click/invoke a Button by accessible Name | `& $ctrl invoke -RunId verify-01 -Name "Add entry" -ControlType Button` |
| Select a Settings tab (`SelectorBarItem`) | `& $ctrl select-item -RunId verify-01 -AutomationId AppearanceTab` |
| Fill a TextBox (`ValuePattern`) | `& $ctrl fill -RunId verify-01 -Name "Spoken phrase" -Value "my email"` |
| Toggle a WinUI ToggleSwitch | `& $ctrl toggle -RunId verify-01 -AutomationId FloatingBarCheckBox -State Off` |
| Select a ComboBox item | `& $ctrl select -RunId verify-01 -AutomationId ThemeComboBox -ItemName "Dark"` |
| Scroll a ScrollViewer | `& $ctrl scroll -RunId verify-01 -AutomationId SettingsPanel -Percent 100` |
| Hover floating pill to expand it | `& $ctrl hover -RunId verify-01 -Window Floating` |
| Resize main window (e.g., compact layout) | `& $ctrl resize -RunId verify-01 -Width 1600 -Height 1200` |
| Read persisted `Settings\settings.json` | `& $ctrl settings -RunId verify-01` |
| Run isolated offline transcription smoke | `& $ctrl transcribe-smoke -RunId verify-01 -Backend Cpu -OutputPath artifacts\verify-shruti\verify-01\smoke-cpu.txt` |

Key stable handles on `main`:
- **Navigation rail:** `HistoryNavButton` (`History, saved transcriptions`), `InsightsNavButton` (`Insights`), `DictionaryNavButton` (`Dictionary`), `SnippetsNavButton` (`Snippets`), `ModelsNavButton` (`Models`), `SettingsNavButton` (`Settings`), `SidebarModel` (`Manage selected speech model`), `CompactModelButton`.
- **Onboarding (`OnboardingLayer`):** `SetupWelcomeAction` (`Get started`), `OnboardingMicrophoneButton` (`Check microphone`), `SetupSpeechModels`, `OnboardingModelActionButton` (`Download and use`), `SetupCleanupOptions`, `SetupCleanupAction`, `SetupShortcutAction`, `SetupFinishAction` (`Open History`).
- **Models (`ModelsPage`):** `CatalogFilterButton` (`Filter speech models by processor`), `CatalogFilterLabel`, `ModelsStatusText`, per-model `Download <DisplayName>` / `Import <DisplayName>` buttons, `ProcessorAutoButton`/`Npu`/`Gpu`/`Cpu`, `Dictation cleanup` jump button, `CloudApiControl`, `QualityControl`.
- **Settings (`SettingsSections`):**
  - `DictationTab`: `AudioDeviceComboBox`, `ChangeHoldShortcutButton`, `PushToTalkCheckBox`, `GlobalHotkeyCheckBox`, `InsertionModeComboBox`, `SaveAudioSwitch`.
  - `AppearanceTab`: `ThemeComboBox`, `FloatingBarCheckBox`, `FloatingBarDisplayModeComboBox`, `FloatingBarMonitorComboBox`, `TrayMenuCheckBox`, `TrayLeftClickComboBox`.
  - `SupportTab`: `DiagnosticsOutcomeText`, `DiagnosticsExpander`, `ReplayWelcome` (`Run setup again`).

## Evidence

Store all proof artifacts under:

```text
artifacts\verify-shruti\<run-id>\
```

`artifacts\` is gitignored and is **never** deleted by `cleanup`.

Proof standards:
1. **Exercise the real user path:** drive controls via UIA (`invoke`, `select-item`, `select`, `toggle`, `fill`, `hover`, `resize`) or the real local transcription CLI (`transcribe-smoke`), not internal setters or mocked state.
2. **Capture action and resulting state:** capture before/after UIA snapshots (`*.uia.txt`) and `PrintWindow` screenshots (`*.png`) showing the Shruti window identity and resulting state.
3. **Verify side effects independently:** whenever a flow persists state (settings, theme, floating bar, dictionary/snippets, onboarding), inspect `<dataDir>\Settings\settings.json` via `settings` **and** confirm survival across `restart`.
4. **Verify CLI/runtime outputs explicitly:** for `transcribe-smoke`, save the command, `SHRUTI_DATA_DIR`, exit code, stdout, and stderr via `-OutputPath`.
5. **Never fake hardware or skip preconditions silently:** if native DLLs, microphone audio, NPU hardware, or network downloads are unavailable in the verification environment, report the unmet precondition honestly (see each feature file's `Gotchas`).

## Cleanup

Always run cleanup at the end of every run — including failed iterations — so isolated processes and scratch directories are never stranded:

```powershell
& $ctrl cleanup -RunId verify-01
```

Cleanup rules:
- **Never kill by process name** (`Stop-Process -Name Shruti.App.WinUI` would terminate a user's running Store or worktree Shruti instance).
- `cleanup` reads `%TEMP%\shruti-verify\<run-id>\session.json`, verifies PID + executable path + start time, terminates **only** that exact owned PID, and removes `%TEMP%\shruti-verify\<run-id>\`.
- `cleanup` **never** deletes `artifacts\verify-shruti\<run-id>\` and prints `evidenceDir` and `evidenceCount` so you can confirm the proof survived teardown.

## Helpers

| File | Purpose | Invocation |
| --- | --- | --- |
| `.agents\skills\verify-shruti\scripts\control-shruti.ps1` | Launch, restart, doctor, UIA drive (`invoke`, `select-item`, `select`, `toggle`, `fill`, `scroll`, `hover`, `resize`), screenshot, settings read-back, CLI transcription smoke, and PID-scoped cleanup | `& ".\.agents\skills\verify-shruti\scripts\control-shruti.ps1" <command> -RunId <id> [options]` |

All commands run in Windows PowerShell 5.1 (`powershell.exe`) using built-in .NET `UIAutomationClient`, `UIAutomationTypes`, and `System.Drawing` assemblies with zero external dependencies.
