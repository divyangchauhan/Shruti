---
name: maintain-verification-skill
description: "Audit and update the project-local verify-shruti verification skill, control-shruti.ps1 harness, and feature map as Shruti changes, then re-prove every changed or added user journey end to end."
---

# Maintain verification skill

Keep `.agents/skills/verify-shruti/` honest as Shruti's UI, settings, library pages, model catalog, cloud API providers, and transcription runtimes evolve. A stale feature map teaches future agents broken selectors and false assumptions.

## 1. Diff the codebase against `verify-shruti`

Inspect recent commits and uncommitted changes (`git status -sb`, `git log -n 15 --oneline`, `git diff`) touching user-facing or runtime surfaces:

- **WinUI shell & pages:** `src/Shruti.App.WinUI/MainWindow.xaml`, `MainWindow.xaml.cs`, `HistoryControl.cs`, `InsightsControl.cs`, `DictionaryControl.cs`, `SnippetsControl.cs`, `ModelCatalogRow.xaml`, `CloudApiProvidersControl.xaml`, `TranscriptQualityControl.xaml`, `FloatingBarManager.cs`, `FloatingMicWindow.cs`, `ShortcutCaptureDialog.cs`, `App.xaml.cs`, `AppComposition.cs`
- **Storage & defaults:** `src/Shruti.Storage/ShrutiSettings.cs`, `AppDataPaths.cs`, `JsonSettingsRepository.cs`
- **Model catalog & runtimes:** `src/Shruti.Models/RecommendedModelCatalog.cs`, `scripts/build*.ps1`, `tools/Shruti.RealIntegration/Program.cs`
- **Windows triggers, tray, & isolation:** `src/Shruti.Platform.Windows/WindowsSingleInstanceCoordinator.cs`, `Win32TrayIconApi.cs`, `WindowsGlobalTriggerService.cs`

Compare what changed against:
- `.agents/skills/verify-shruti/SKILL.md`
- `.agents/skills/verify-shruti/scripts/control-shruti.ps1`
- `.agents/skills/verify-shruti/features/README.md` and every file in `.agents/skills/verify-shruti/features/`

Look specifically for:
1. **New user-facing features or entry points** (pages, nav buttons, Settings tabs, dialogs, settings rows, model catalog entries, CLI flags) missing from the feature map.
2. **Renamed, moved, or removed UI handles** (`x:Name` / `AutomationId`, `AutomationProperties.Name`, SelectorBar tabs, ComboBox items, ToggleSwitches, button text).
3. **Changed defaults or preconditions** (new onboarding steps, new `ShrutiSettings` properties, changed native DLL staging paths, changed isolation env vars).
4. **Obsolete or newly discovered gotchas** (scroll positions, disabled states, DPI/layout breakpoints, offscreen controls, co-running floating pills).

## 2. Update the skill, harness, and feature map

Apply targeted updates so every file remains literal and self-contained for a cold-start agent:

- **Harness (`scripts/control-shruti.ps1`):** update readiness checks, seed settings, window selectors, UIA patterns, or `doctor` checks if startup or control interactions changed. Preserve PID-scoped teardown (`cleanup` must never kill by process name and must never delete `artifacts\verify-shruti\<run-id>\`).
- **Skill guide (`SKILL.md`):** update Launch, Doctor, Drive, Evidence, Cleanup, or Helpers to match current build commands, handles, and artifacts. Leave no placeholders.
- **Feature map (`features/*.md` & `features/README.md`):**
  - Update affected feature files and add a new file for any major new user-facing surface, keeping `features/README.md` in sync.
  - Preserve the exact feature entry contract: H1 title + one-paragraph user-visible summary, followed by the four H2 sections in order:
    1. `## Sub-features`
    2. `## How to get to it (user POV)`
    3. `## Driving it with control-shruti` (starts with `Preconditions:` and pairs each action with a literal command and observable result)
    4. `## Gotchas`
  - Never weaken a recipe to hide a missing precondition (native runtimes, network, microphone, NPU, installed model); document the unmet precondition in `Gotchas` instead.

## 3. Re-prove every changed or added journey

Never leave edited recipes unexecuted. Build the latest repo binary if source files changed:

```powershell
dotnet build src\Shruti.App.WinUI\Shruti.App.WinUI.csproj --configuration Release -p:Platform=x64
```

Then execute every added or modified feature recipe literally through `$ctrl = ".\.agents\skills\verify-shruti\scripts\control-shruti.ps1"`:

1. `launch` (empty data dir for onboarding; `-SkipOnboarding` for main-window recipes) with a unique `-RunId`.
2. `doctor` — require `healthy: true`, repo `exePath`, and isolated `dataDir`.
3. Drive the feature steps and capture before/after UIA snapshots (`*.uia.txt`), `PrintWindow` screenshots (`*.png`), disk side effects (`settings` / `restart`), or CLI output (`transcribe-smoke -OutputPath ...`) under `artifacts\verify-shruti\<run-id>\`.
4. Always run `& $ctrl cleanup -RunId <run-id>` in a `finally` block — including after failed attempts — so no repo process or temp scratch dir is stranded.
5. Confirm after cleanup that all proof artifacts still exist in `artifacts\verify-shruti\<run-id>\` and that no repo `Shruti.App.WinUI.exe` process remains running (any installed Store or other worktree Shruti instance must remain untouched).

## 4. Report maintenance results

Summarize concisely:
- **Code drift found** (or confirm none if the map already matched).
- **Files updated** in `.agents/skills/verify-shruti/` with clickable links.
- **Journeys re-proved**, the proof artifact directory (`artifacts\verify-shruti\<run-id>\`), and confirmation that artifacts survived cleanup.
- **Blocked or skipped paths** (if any) with the exact command and unmet precondition.
