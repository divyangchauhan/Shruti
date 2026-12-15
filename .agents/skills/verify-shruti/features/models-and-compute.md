# Models and compute

Models and compute lets a user browse Shruti's local speech-recognition catalog (GGML Whisper models, OpenVINO Whisper INT8, CrispASR/Cohere models), filter models by processor compatibility via `CatalogFilterButton`, configure processor selection (`Auto`, `NPU`, `GPU`, `CPU`), and access optional Cloud API providers and local Dictation cleanup models.

## Sub-features

- `models-catalog-list` lists local speech models (`Whisper tiny.en`, `Whisper base INT8`, `Whisper base.en`, `Whisper small.en`, `Cohere Transcribe 2 Nano (450M) Q8`, `Whisper large-v3-turbo Q5 (Multilingual)`) with size, language, compatibility details link, and `Download <DisplayName>` / `Import <DisplayName>` actions.
- `models-processor-filter` opens `CatalogFilterButton` (`Filter speech models by processor`) to filter the speech model list by processor compatibility and updates `CatalogFilterLabel`.
- `models-processor-preference` exposes `ProcessorAutoButton`, `ProcessorNpuButton`, `ProcessorGpuButton`, and `ProcessorCpuButton` plus `SelectedModelStatusText` and `ProcessorResolutionText`.
- `models-cloud-and-cleanup` exposes the `Dictation cleanup` jump button, `CloudApiControl` (Cloud API providers), and `QualityControl` (Dictation cleanup models) further down `ModelsPage`.

## How to get to it (user POV)

- Choose `Models` (`ModelsNavButton`) in the left navigation rail.
- Click the `Speech model` card (`SidebarModel`) at the bottom of the navigation rail (or `CompactModelButton` in compact windows).
- Click `Open Models` on `History` when no speech model is installed.

## Driving it with control-shruti

Preconditions:

- `$ctrl = ".\.agents\skills\verify-shruti\scripts\control-shruti.ps1"` and `$runId = "models-proof"`.
- Launch Shruti from the main-window baseline: `& $ctrl launch -RunId $runId -SkipOnboarding`.
- `& $ctrl doctor -RunId $runId` reports `healthy: true`. Check `whisperRuntime` and `openVinoRuntime` when verifying live hardware processor availability.

- **Open Models page and capture catalog.** Navigate via `ModelsNavButton`. Run `& $ctrl invoke -RunId $runId -AutomationId ModelsNavButton`, `& $ctrl snapshot -RunId $runId -OutputPath "artifacts\verify-shruti\$runId\01-models-top.uia.txt"`, and `& $ctrl screenshot -RunId $runId -OutputPath "artifacts\verify-shruti\$runId\01-models-top.png"`. `ModelsPage`, `CatalogFilterButton` (`All speech models`), `ModelsStatusText` (`Download a speech model or import a model file to start dictating.`), and catalog rows with `Download <DisplayName>` / `Import <DisplayName>` buttons appear.
- **Scroll to processor preference, Cloud API, and Dictation cleanup.** Scroll `ModelsPage` down to inspect `Processor*Button`, `CloudApiControl`, and `QualityControl`. Run `& $ctrl scroll -RunId $runId -AutomationId ModelsPage -Percent 60`, `& $ctrl snapshot -RunId $runId -OutputPath "artifacts\verify-shruti\$runId\02-models-mid.uia.txt"`, `& $ctrl scroll -RunId $runId -AutomationId ModelsPage -Percent 100`, `& $ctrl snapshot -RunId $runId -OutputPath "artifacts\verify-shruti\$runId\03-models-bottom.uia.txt"`, and `& $ctrl screenshot -RunId $runId -OutputPath "artifacts\verify-shruti\$runId\03-models-bottom.png"`. Processor buttons (`ProcessorAutoButton`, `ProcessorNpuButton`, `ProcessorGpuButton`, `ProcessorCpuButton`), Cloud API provider settings, and Dictation cleanup controls appear.
- **Use Dictation cleanup jump button.** Scroll back to top (`& $ctrl scroll -RunId $runId -AutomationId ModelsPage -Percent 0`) and invoke `Dictation cleanup` (`& $ctrl invoke -RunId $runId -Name "Dictation cleanup" -ControlType Button`). `ModelsPage` scrolls directly to the Dictation cleanup section.
- **Proof and cleanup.** Confirm snapshots and PNGs exist under `artifacts\verify-shruti\$runId\`, then run `& $ctrl cleanup -RunId $runId`.

## Gotchas

- `Whisper base INT8` is an OpenVINO bundle (`Download only`) and intentionally omits an `Import` button.
- Local model downloads fetch 77 MB–574 MB from Hugging Face and verify SHA-1/SHA-256 checksums before marking a model installed. Do not attempt full UI downloads in offline runs; report the network precondition honestly.
- If `shruti_whisper.dll` or `openvino_genai_c.dll` is not staged beside `Shruti.App.WinUI.exe` (`doctor` reports `whisperRuntime: false` or `openVinoRuntime: false`), run `.\scripts\build.ps1 -Configuration Release` before verifying hardware backend availability.
