# Navigation and library

Navigation and library lets a user move across Shruti's six primary sections (`History`, `Insights`, `Dictionary`, `Snippets`, `Models`, and `Settings`), inspect each library page's empty and action controls, jump to Models from the sidebar model card, and use the responsive compact header when the window narrows.

## Sub-features

- `nav-primary-sections` switches cleanly between `History`, `Insights`, `Dictionary`, `Snippets`, `Models`, and `Settings` from the left navigation rail.
- `nav-library-empty-states` displays the expected empty states and entry actions on `History` (`Open Models`), `Insights` (`Refresh`, `No dictations yet`), `Dictionary` (`Add entry`, `Suggest corrections after dictation`, `Change language`), and `Snippets` (`Add snippet`, `Change language`).
- `nav-model-shortcut` opens `Models` from `SidebarModel` (`Manage selected speech model`) at the bottom of the navigation rail.
- `layout-compact-responsive` adapts the navigation layout and reveals `CompactModelButton` when resized to a narrow window width, and restores `SidebarModel` when widened.

## How to get to it (user POV)

- Click `History`, `Insights`, `Dictionary`, `Snippets`, `Models`, or `Settings` in the left navigation rail.
- Click the `Speech model` card (`SidebarModel`) at the bottom of the sidebar, or `Open Models` on an empty `History` page, to jump to `Models`.
- Resize the main Shruti window narrower and wider to switch between compact and expanded navigation layouts.

## Driving it with control-shruti

Preconditions:

- `$ctrl = ".\.agents\skills\verify-shruti\scripts\control-shruti.ps1"` and `$runId = "nav-library-proof"`.
- Launch Shruti from the main-window baseline: `& $ctrl launch -RunId $runId -SkipOnboarding`.
- `& $ctrl doctor -RunId $runId` reports `healthy: true`.

- **Verify History landing page.** Capture the initial `History` view. Run `& $ctrl snapshot -RunId $runId -OutputPath "artifacts\verify-shruti\$runId\01-history.uia.txt"` and `& $ctrl screenshot -RunId $runId -OutputPath "artifacts\verify-shruti\$runId\01-history.png"`. `HistoryNavButton`, `SidebarModel`, `Download a speech model to start`, and `Open Models` appear.
- **Open Insights.** Choose `Insights`. Run `& $ctrl invoke -RunId $runId -AutomationId InsightsNavButton` and `& $ctrl snapshot -RunId $runId -OutputPath "artifacts\verify-shruti\$runId\02-insights.uia.txt"`. `Insights`, `Refresh`, and `No dictations yet` appear.
- **Open Dictionary and inspect controls.** Choose `Dictionary`. Run `& $ctrl invoke -RunId $runId -AutomationId DictionaryNavButton` and `& $ctrl snapshot -RunId $runId -OutputPath "artifacts\verify-shruti\$runId\03-dictionary.uia.txt"`. `Dictionary`, `Add entry`, the `Suggest corrections after dictation` toggle (`Toggle=Off`), `No English entries yet`, and `Change language` appear.
- **Open Snippets and inspect controls.** Choose `Snippets`. Run `& $ctrl invoke -RunId $runId -AutomationId SnippetsNavButton` and `& $ctrl snapshot -RunId $runId -OutputPath "artifacts\verify-shruti\$runId\04-snippets.uia.txt"`. `Snippets`, `Add snippet`, `No English snippets yet`, and `Change language` appear.
- **Jump to Models via sidebar card.** Choose `SidebarModel`. Run `& $ctrl invoke -RunId $runId -AutomationId SidebarModel` and `& $ctrl snapshot -RunId $runId -OutputPath "artifacts\verify-shruti\$runId\05-models.uia.txt"`. `ModelsPage` and `CatalogFilterButton` appear.
- **Verify compact window resize and restore.** Return to `History`, narrow the window, capture snapshot/screenshot, then widen back. Run `& $ctrl invoke -RunId $runId -AutomationId HistoryNavButton`, `& $ctrl resize -RunId $runId -Width 1500 -Height 1100`, `& $ctrl snapshot -RunId $runId -OutputPath "artifacts\verify-shruti\$runId\06-compact.uia.txt"`, `& $ctrl screenshot -RunId $runId -OutputPath "artifacts\verify-shruti\$runId\06-compact.png"`, and `& $ctrl resize -RunId $runId -Width 2160 -Height 1440`. The layout adapts cleanly without clipping primary controls.
- **Proof and cleanup.** Confirm all snapshots and PNGs exist under `artifacts\verify-shruti\$runId\`, then run `& $ctrl cleanup -RunId $runId`.

## Gotchas

- `resize` takes physical pixels (`SetWindowPos`), whereas XAML responsive breakpoints evaluate in DIPs. Check `doctor`'s initial `mainWindowBounds` to scale pixel widths appropriately on 150% or 200% DPI monitors.
- `Open Models` on `History` is only shown when no speech model is installed in `<dataDir>\Models`.
- `Dictionary` and `Snippets` store entries in `<dataDir>\shruti.db`; they are automatically isolated per verification run via `SHRUTI_DATA_DIR`.
