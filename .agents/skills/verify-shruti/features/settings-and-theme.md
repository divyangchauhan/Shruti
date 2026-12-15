# Settings and theme

Settings and theme organizes Shruti's preferences across three tabs (`Dictation`, `Appearance`, and `Support`), letting a user configure insertion mode, audio saving, triggers, Light/Dark/Windows theme, floating dictation bar visibility and monitor placement, and tray left-click behavior, with every change reflected live and persisted to `Settings\settings.json` across restarts.

## Sub-features

- `settings-section-tabs` switches between `DictationTab`, `AppearanceTab`, and `SupportTab` inside `SettingsSections`.
- `settings-dictation-controls` updates `InsertionModeComboBox` (`Auto-insert`, `Preview first`, `Copy only`) and `SaveAudioSwitch` (`Save dictation audio`).
- `settings-appearance-theme` switches `ThemeComboBox` (`Use Windows setting`, `Light`, `Dark`) and re-renders window surfaces immediately.
- `settings-floating-bar-and-tray` toggles `FloatingBarCheckBox` (`Show floating dictation bar`), hiding or showing the floating pill window immediately, and configures `TrayLeftClickComboBox` (`Open Settings` vs dictation toggle) and `TrayMenuCheckBox`.
- `settings-restart-persistence` reloads all saved values identically after restarting the isolated instance.

## How to get to it (user POV)

- Choose `Settings` (`SettingsNavButton`) in the left navigation rail.
- Left-click the Shruti system tray icon (when `Tray icon left-click` is set to `Open Settings`) or right-click the tray icon and choose `Settings`.
- Right-click the floating dictation bar and choose `Settings`, or hover it and click `Open settings`.

## Driving it with control-shruti

Preconditions:

- `$ctrl = ".\.agents\skills\verify-shruti\scripts\control-shruti.ps1"` and `$runId = "settings-proof"`.
- Launch Shruti from the main-window baseline: `& $ctrl launch -RunId $runId -SkipOnboarding`.
- `& $ctrl doctor -RunId $runId` reports `healthy: true` and `floatingVisible: true`.

- **Open Settings -> Dictation and capture baseline.** Navigate to `Settings` (defaults to `DictationTab`). Run `& $ctrl invoke -RunId $runId -AutomationId SettingsNavButton`, `& $ctrl snapshot -RunId $runId -OutputPath "artifacts\verify-shruti\$runId\01-settings-dictation-before.uia.txt"`, and `& $ctrl screenshot -RunId $runId -OutputPath "artifacts\verify-shruti\$runId\01-settings-dictation-before.png"`. `DictationTab` has `IsSelected=True`, `InsertionModeComboBox` shows `Selected=Auto-insert`, and `SaveAudioSwitch` shows `Toggle=Off`.
- **Change insertion mode and audio retention.** Select `Preview first` and enable `Save dictation audio`. Run `& $ctrl select -RunId $runId -AutomationId InsertionModeComboBox -ItemName "Preview first"` and `& $ctrl toggle -RunId $runId -AutomationId SaveAudioSwitch -State On`. Outputs report `Selected=Preview first` and `after: "On"`.
- **Switch to Appearance tab and change Theme to Light.** Select `AppearanceTab`, switch `ThemeComboBox` to `Light`, and capture visual proof. Run `& $ctrl select-item -RunId $runId -AutomationId AppearanceTab`, `& $ctrl select -RunId $runId -AutomationId ThemeComboBox -ItemName "Light"`, and `& $ctrl screenshot -RunId $runId -OutputPath "artifacts\verify-shruti\$runId\02-settings-light.png"`. `AppearanceTab` has `IsSelected=True`, `ThemeComboBox` reports `Selected=Light`, and the screenshot visibly renders the Light palette.
- **Hide the floating dictation bar.** Toggle `FloatingBarCheckBox` off and verify via `doctor`. Run `& $ctrl toggle -RunId $runId -AutomationId FloatingBarCheckBox -State Off` and `& $ctrl doctor -RunId $runId`. `toggle` reports `before: "On"`, `after: "Off"`, and `doctor` reports `floatingVisible: false` (`floatingCount: 0`).
- **Verify side effects on disk.** Read `<dataDir>\Settings\settings.json`. Run `& $ctrl settings -RunId $runId | Set-Content -LiteralPath "artifacts\verify-shruti\$runId\03-settings-disk.json" -Encoding UTF8` and inspect the JSON. Confirm `insertionMode` is `1` (`PreviewFirst`), `audioRetentionPolicy` is `1` (`Keep`), `themePreference` is `1` (`Light`), and `showFloatingBar` is `false`.
- **Confirm persistence across restart.** Restart the owned instance, re-open `Settings`, inspect both `DictationTab` and `AppearanceTab`, and verify `doctor`. Run `& $ctrl restart -RunId $runId`, `& $ctrl doctor -RunId $runId`, `& $ctrl invoke -RunId $runId -AutomationId SettingsNavButton`, `& $ctrl snapshot -RunId $runId -OutputPath "artifacts\verify-shruti\$runId\04-dictation-after-restart.uia.txt"`, `& $ctrl select-item -RunId $runId -AutomationId AppearanceTab`, `& $ctrl snapshot -RunId $runId -OutputPath "artifacts\verify-shruti\$runId\05-appearance-after-restart.uia.txt"`, and `& $ctrl screenshot -RunId $runId -OutputPath "artifacts\verify-shruti\$runId\05-appearance-after-restart.png"`. `doctor` still reports `floatingVisible: false`, `InsertionModeComboBox` remains `Preview first`, `SaveAudioSwitch` remains `On`, `ThemeComboBox` remains `Light`, and `FloatingBarCheckBox` remains `Off`.
- **Inspect Support tab and clean up.** Select `SupportTab` (`& $ctrl select-item -RunId $runId -AutomationId SupportTab`) to verify `DiagnosticsOutcomeText` and `ReplayWelcome` (`Run setup again`), then run `& $ctrl cleanup -RunId $runId` and confirm all proof files survive under `artifacts\verify-shruti\$runId\`.

## Gotchas

- Settings tabs use WinUI 3 `SelectorBarItem` (`SelectionItemPattern`), not `Button` (`InvokePattern`). Always switch tabs with `control-shruti.ps1 select-item -AutomationId <DictationTab|AppearanceTab|SupportTab>`, not `invoke`.
- `Settings\settings.json` serializes enums as integers (`insertionMode`: `0=AutoInsert, 1=PreviewFirst, 2=CopyOnly`; `themePreference`: `0=System, 1=Light, 2=Dark`; `audioRetentionPolicy`: `0=DeleteAfterTranscription, 1=Keep`; `backendPreference`: `0=Auto, 1=Npu, 2=Gpu, 3=Cpu, 4=Cloud`).
- On a Windows host already using Dark mode, `Use Windows setting` renders dark by default — switch to `Light` (or `Light` then `Dark`) when you need visible color contrast in before/after screenshots.
- Enabling `GlobalHotkeyCheckBox` while `PushToTalkCheckBox` uses the same gesture (`Ctrl+Win+Space`) triggers duplicate-shortcut validation in `TriggerStatusText`.
