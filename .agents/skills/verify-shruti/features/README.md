# Shruti verification map

This directory is the maintained source for verifying the user-facing behavior of Shruti. Read the index before driving the app, then use the matching feature file as the recipe.

## Baseline preconditions

- Build `src\Shruti.App.WinUI\Shruti.App.WinUI.csproj` for `x64` (`Release` recommended; run `.\scripts\build.ps1 -Configuration Release` first when local `whisper.cpp` / OpenVINO native runtimes are needed).
- Launch an isolated verification instance with `$ctrl = ".\.agents\skills\verify-shruti\scripts\control-shruti.ps1"`.
- Every run receives its own disposable `SHRUTI_DATA_DIR` (`%TEMP%\shruti-verify\<run-id>\data`) and `SHRUTI_INSTANCE_ID` (`verify-<run-id>`), so concurrent runs and any installed Store Shruti instance never share state.
- Use `& $ctrl launch -RunId <id>` for empty-state first-run recipes (`onboarding.md`), and `& $ctrl launch -RunId <id> -SkipOnboarding` for recipes that begin in the main window (`History`).
- Run `& $ctrl doctor -RunId <id>` before driving controls and require `healthy: true`, the expected repo `exePath`, and the expected isolated `dataDir`.
- Never drive an instance that was not started by this verification run.

## Driving conventions

- Start every recipe from the stated preconditions.
- Prefer stable `AutomationId` values and accessible `Name` properties over screen coordinates or tab order.
- Treat every command as literal. Keep quoted names and flags unchanged.
- Run UI actions, snapshots, screenshots, restarts, settings reads, and cleanup through `control-shruti.ps1`.
- Store all proof artifacts under `artifacts\verify-shruti\<run-id>\`. Do not remove proof artifacts during cleanup.
- Always run `& $ctrl cleanup -RunId <id>` in a `finally` block (including after failures) so no process or scratch directory is left behind.

## Proof and skip reporting

- Capture the user action and the resulting state, not only the final screen.
- UI proof includes a UIA snapshot (`*.uia.txt`) and a `PrintWindow` PNG screenshot (`*.png`) showing the Shruti window identity and resulting state.
- Persistence proof includes reading `<dataDir>\Settings\settings.json` via `settings` and confirming the same state after `restart`.
- CLI transcription proof includes the command, `SHRUTI_DATA_DIR`, stdout, stderr, and exit code saved with `-OutputPath`.
- Record the feature ID and entry point used with every artifact.
- Report an unreachable path (for example, missing native DLLs, missing NPU hardware, no microphone audio, or offline model download) with the attempted command and the unmet precondition.
- Do not report a skipped entry point as verified through a different path.

## Feature entry contract

Each feature file starts with an H1 title and one paragraph describing the user-visible behavior. It then uses exactly four H2 sections in this order.

1. `Sub-features` lists short IDs with one line for each behavior.
2. `How to get to it (user POV)` lists every user entry point.
3. `Driving it with control-shruti` starts with `Preconditions:` and uses labeled bullets that pair each user action with an exact command and observable result.
4. `Gotchas` lists traps that can waste or invalidate a verification run.

Keep implementation details out of the map. Name only user paths, stable handles, required state, commands, and observable proof.

## Features

- [Onboarding](./onboarding.md) covers first-run 6-step setup from an empty data directory, advancing into the microphone check, hiding the floating bar during setup, and replaying setup from Settings -> Support.
- [Navigation and library](./navigation-and-library.md) covers navigating across History, Insights, Dictionary, Snippets, Models, and Settings, verifying empty states and sidebar/compact model controls.
- [Settings and theme](./settings-and-theme.md) covers switching between Settings tabs (`Dictation`, `Appearance`, `Support`), changing insertion mode, audio saving, Light/Dark/Windows theme, floating bar visibility/monitor options, and tray left-click behavior with disk and restart persistence.
- [Models and compute](./models-and-compute.md) covers browsing the local speech model catalog, filtering by processor via `CatalogFilterButton`, checking `Processor*Button` readiness controls, Cloud API providers, and Dictation cleanup.
- [Dictation and transcription](./dictation-and-transcription.md) covers the floating dictation pill, the shortcut capture dialog, and isolated offline `whisper.cpp`/OpenVINO transcription plus silence rejection.
