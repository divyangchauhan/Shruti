# Onboarding

Onboarding guides first-time Shruti users through six setup steps (`Welcome`, `Microphone`, `Speech model`, `Cleanup`, `Shortcut`, and `Finish`), hides the floating dictation bar until setup is complete, opens directly into `History` on subsequent launches once `hasCompletedOnboarding` is persisted, and lets users rerun setup anytime from Settings -> Support.

## Sub-features

- `onboarding-empty-launch` shows the `Set up Shruti` step rail and `Dictate on your PC` welcome step while keeping the floating dictation bar hidden on first launch from an empty data directory.
- `onboarding-advance` advances from `Welcome` to `Microphone` when the user chooses `Get started` (`SetupWelcomeAction`).
- `onboarding-restart-without-finish` returns to `Welcome` if the app is closed before finishing setup.
- `onboarding-replay` reopens the setup flow from Settings -> Support via `Run setup again` (`ReplayWelcome`) and hides the floating dictation bar again.

## How to get to it (user POV)

- Launch Shruti with an empty data directory (or a `Settings\settings.json` where `hasCompletedOnboarding` is `false`).
- Open `Settings`, select the `Support` tab (`SupportTab`), and choose `Run setup again` (`ReplayWelcome`).

## Driving it with control-shruti

Preconditions:

- `$ctrl = ".\.agents\skills\verify-shruti\scripts\control-shruti.ps1"` and `$runId = "onboarding-proof"`.
- Launch Shruti from an empty disposable data directory: `& $ctrl launch -RunId $runId` (do **not** pass `-SkipOnboarding`).
- `& $ctrl doctor -RunId $runId` reports `healthy: true`, `floatingVisible: false`, and the expected isolated `dataDir`.

- **Capture initial welcome state.** Inspect the welcome overlay before taking action. Run `& $ctrl snapshot -RunId $runId -OutputPath "artifacts\verify-shruti\$runId\01-welcome.uia.txt"` and `& $ctrl screenshot -RunId $runId -OutputPath "artifacts\verify-shruti\$runId\01-welcome.png"`. The snapshot shows `Set up Shruti`, the six step indicators (`Welcome, current step` through `Finish, upcoming`), `Dictate on your PC`, and `SetupWelcomeAction` (`Get started`), while `doctor` reports `floatingVisible: false`.
- **Advance to microphone step.** Choose `Get started`. Run `& $ctrl invoke -RunId $runId -AutomationId SetupWelcomeAction` and `& $ctrl snapshot -RunId $runId -OutputPath "artifacts\verify-shruti\$runId\02-mic-step.uia.txt"`. `OnboardingMicrophoneButton` (`Check microphone`) appears and the step rail marks `Microphone` as the current step.
- **Verify setup replays cleanly from Settings -> Support.** Clean up the empty run (`& $ctrl cleanup -RunId $runId`), launch a baseline run where onboarding is already complete (`& $ctrl launch -RunId "$runId-replay" -SkipOnboarding`), confirm `doctor` reports `floatingVisible: true`, then navigate to `Settings` -> `Support` -> `Run setup again`. Run `& $ctrl invoke -RunId "$runId-replay" -AutomationId SettingsNavButton`, `& $ctrl select-item -RunId "$runId-replay" -AutomationId SupportTab`, `& $ctrl invoke -RunId "$runId-replay" -AutomationId ReplayWelcome`, `& $ctrl snapshot -RunId "$runId-replay" -OutputPath "artifacts\verify-shruti\$runId-replay\03-replayed.uia.txt"`, and `& $ctrl doctor -RunId "$runId-replay"`. `SetupWelcomeAction` (`Get started`) and `Dictate on your PC` reappear, and `doctor` reports `floatingVisible: false`.
- **Proof and cleanup.** Capture screenshots under `artifacts\verify-shruti\`, then run `& $ctrl cleanup -RunId "$runId-replay"` and verify all proof artifacts survive cleanup.

## Gotchas

- The current 6-step onboarding flow on `main` does not include a `Skip setup` button. Completing the full flow interactively requires a working microphone (`Check microphone` captures frames within 10 seconds) and installing or selecting a speech model (`Download and use`). For recipes that start from the main shell without downloading a model, pass `-SkipOnboarding` to `launch`.
- If the microphone check or model download precondition is missing in a headless or offline environment, report the step as blocked with its unmet precondition rather than weakening the check.
- `OnboardingLayer` overlays the main window via `Canvas.ZIndex="100"`; assert presence or absence of `SetupWelcomeAction` / `OnboardingMicrophoneButton` rather than background elements.
