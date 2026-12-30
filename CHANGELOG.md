# Changelog

All notable changes to **LLM Budget Tracker (Windows)** are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/).

## [0.3.3] - 2026-12-30

### Added

* **Floating Widget Borderless Blend Style & Horizontal Strip Layout (`FloatingWidgetWindow`, `WidgetLayoutStrategy`, `TaskbarWidgetOptions`, `SettingsWindow`, `ShellPreferencesViewModel`)**
  * Added **Multi-Metric Layout** (`Row stack` / `Horizontal strip`) and **Visual Style** (`Smoked glass pill` / `Borderless blend`) controls for floating mode under **Settings → Taskbar & Widget**, unifying the `NativeTaskbarBlend` visual style label as **Borderless blend** across both docked and floating modes.
  * Enabled horizontal side-by-side multi-metric rendering in floating mode (up to 680 DIPs wide) with independent per-layout width/height persistence (`WindowBoundsPersistence`) and automatic work-area clamping (`ScreenPlacementMath.ClampDipRectOriginToWorkArea`) when switching layouts, restoring bounds, or undocking from the taskbar.
* **Tests**
  * Added unit and Windows integration tests in `TaskbarDockingTests`, `ScreenPlacementTests`, and `WindowsServicesTests` covering floating layout/style storage, work-area clamping, and per-layout floating widget size persistence.

## [0.3.2] - 2026-12-27

### Fixed

* **Taskbar-Docked Progress Bar Z-Order & Flicker (`TaskbarDockController`, `FloatingWidgetWindow`)**
  * Bound the docked progress bar widget as a Win32 owned window (`GWLP_HWNDPARENT`) of the active taskbar (`Shell_TrayWnd` / `Shell_SecondaryTrayWnd`) with popup-safe Z-order placement immediately above the taskbar surface, eliminating vanishing behind the taskbar and right-click flickering while allowing taskbar menus, Jump Lists, and Start Menu to layer cleanly on top.
  * Fixed `_isSuspended` staying stuck `true` in `TaskbarDockController.Configure(...)` after an earlier drag-undock, which previously prevented Z-order reconciliation after re-docking.
  * Excluded Windows 11 shell popup windows and host processes (`XamlExplorerHostIslandWindow`, `TopLevelWindowForOverflowXamlIsland`, `explorer`, `ShellExperienceHost`, `StartMenuExperienceHost`, etc.) from fullscreen-hide detection.
  * Isolated **Keep floating window always on top of other windows** (`FloatingWidgetTopmost`) strictly to Floating mode with explicit `HWND_TOPMOST` / `HWND_NOTOPMOST` syncing so it never interferes with docked taskbar behavior.
* **Seamless Drag-Off-Taskbar Undocking (`FloatingWidgetWindow`)**
  * Kept mouse capture continuous across the vertical undock transition so dragging the docked widget away from the taskbar smoothly follows the cursor across monitors/DPI scales until released, instead of dropping capture at the bottom screen edge.
  * Added `LostMouseCapture` cleanup and physical-pixel `GetWindowRect` drop detection for accurate multi-monitor docking/undocking.

## [0.3.1] - 2026-12-26

### Changed

* **Unified Fluent Context Menu (`AppContextMenuFactory`, `TrayController`, `FloatingWidgetWindow`)**
  * Replaced the legacy WinForms `ContextMenuStrip` on the system tray icon with the Windows 11 Fluent WPF `ContextMenu` (`ThemeMode="System"`), positioned via a hidden `WS_EX_TOOLWINDOW` host at the physical cursor point for reliable multi-monitor/mixed-DPI rendering and click-outside/`Esc` dismissal.
  * Aligned both the system tray icon and the progress bar widget right-click menus onto a single shared 7-item menu (`Open Overview`, `Open Dashboard`, `Show Progress Bar Widget`, `Dock Widget to Taskbar`, `Refresh Now`, `Settings...`, `Quit App`), keeping detailed widget customization inside **Settings → Taskbar & Widget**.
* **Tests**
  * Added an STA integration test in `LLMBudgetTracker.App.Tests` verifying `AppContextMenuFactory` items and checkable states.

## [0.3.0] - 2026-12-26

### Removed

* **Provider System Tray Icons (`TrayIconRenderer`, `TrayController`, `AntigravityViewModel`)**
  * Removed dynamic per-provider and per-metric system tray icons (`TrayIconRenderer`, multi-slot tray icon rendering, corner badges, `Show Provider Tray Icons` toggles, and Antigravity tray mode / pinned bucket / separate icon settings).
  * The permanent **LLM Budget Tracker** app tray icon remains in the system tray with its live Fluent hover tooltip summarizing active LiteLLM and Antigravity/Gemini usage, alongside the optional Progress Bar Widget (floating or docked on the Windows taskbar) supporting all 6 indicator styles.

### Changed

* **Streamlined Settings Navigation (`SettingsWindow`)**
  * Removed the **Appearance & Tray** page and merged **Style & Format** (**Indicator Style**, **Line Position**, **LiteLLM Value Format**, and **Show remaining instead of used**) into **Taskbar & Widget**, simplifying Settings to three pages: **Providers**, **Taskbar & Widget**, and **General**.

## [0.2.9] - 2026-12-26

### Fixed

* **x64 Self-Update Compatibility from `v0.2.2` (`installer`, `release.yml`, `UpdateChecker`)**
  * Renamed the Windows ARM64 installer asset from `LLMBudgetTracker-Setup-<version>-arm64.exe` to `LLMBudgetTracker-ARM64-Setup-<version>.exe`. Because `-` sorts before `.` in ASCII, GitHub Releases previously returned the ARM64 installer ahead of the x64 installer, causing `v0.2.2`'s updater (which matched the first `LLMBudgetTracker-Setup-*.exe` asset) to download and install the ARM64 build on x64 PCs.
  * Added `ArchitecturesAllowed` (`x64compatible` / `arm64`) to `installer/LLMBudgetTracker.iss` so Inno Setup strictly refuses to install an ARM64 package on an x64 system.
  * Updated `UpdateChecker` and `WindowsUpdateInstaller` to match `LLMBudgetTracker-ARM64-Setup-*.exe` on ARM64 and `LLMBudgetTracker-Setup-*.exe` on x64.

## [0.2.8] - 2026-12-26

### Added

* **Windows Integration Test Suite (`LLMBudgetTracker.App.Tests`)**
  * Added a `net11.0-windows` xUnit test project wired into `LLMBudgetTracker.sln`, `ci.yml`, and `release.yml`, covering `JsonSettingsStore` debouncing/flush/corruption recovery, `CredentialManagerStore` isolated round-trips, `AesGcmEncryptedStore` tamper/AAD-swap detection and legacy migration, `WindowsUpdateInstaller` SHA-256 & redirect enforcement, `CrashLogger` redaction/rotation, and `TrayIconRenderer` rendering across all indicator styles.
* **Windows ARM64 Installer & Auto-Updater Support**
  * Parameterized `installer/LLMBudgetTracker.iss` with `/DMyAppArch=arm64` (`LLMBudgetTracker-Setup-<version>-arm64.exe`), added the ARM64 installer build to `.github/workflows/release.yml`, and updated `UpdateChecker` & `WindowsUpdateInstaller` to match the running CPU architecture (`x64` or `arm64`).

### Changed

* **Strict Build Warnings Hygiene**
  * Enabled `<TreatWarningsAsErrors>true</TreatWarningsAsErrors>` in `Directory.Build.props`.

## [0.2.7] - 2026-12-26

### Changed

* **Replaced `LiveChartsCore` Pre-Release Dependency with Native SkiaSharp Charts**
  * Added reusable `BarChartControl` (stacked/single-series bar charts with legends and hover pills) and `QuotaTrendChartControl` (0–100% multi-series time trend charts with hover inspection) under `src/LLMBudgetTracker.App/Controls/`.
  * Replaced all `LiveChartsCore.SkiaSharpView.WPF` charts in `PopoverWindow` and `DashboardWindow`, switched directly to `SkiaSharp.Views.WPF 3.116.1`, and removed the pre-release RC dependency.
* **Extracted `ShellPreferencesViewModel`**
  * Extracted shared shell, tray, floating/docked widget, and provider-tab preferences out of `BudgetViewModel` into a dedicated `ShellPreferencesViewModel` (`BudgetViewModel.Shell`) while preserving full property forwarding compatibility.
* **Global Unhandled Exception Crash Logging**
  * Added `CrashLogger` (`%LOCALAPPDATA%\LLMBudgetTracker\crash.log` with `ResponseSanitizer` redaction and 256 KB rotation) wired to `DispatcherUnhandledException`, `AppDomain.CurrentDomain.UnhandledException`, and `TaskScheduler.UnobservedTaskException` in `App.xaml.cs`.
* **Cleanup & Documentation Sync**
  * Implemented `IDisposable` on `AntigravityViewModel` (disposed on exit), removed the dead rate-limit delay branch in `BudgetViewModel.WithRetryAsync`, removed the unused `clipboard` parameter from `UpdateViewModel`, and updated `AGENTS.md` and `README.md` to reflect the current stack and packaging.

## [0.2.6] - 2026-12-26

### Security

* **Deeper Diagnostic Log Sanitization (`ResponseSanitizer`, `AntigravityViewModel`)**
  * Updated `ResponseSanitizer` to sanitize JSON string leaf values (redacting embedded email addresses, `Bearer` tokens, and `sk-...` API keys even inside non-secret fields like `user_id` or error messages).
  * Routed `AntigravityViewModel` CLI diagnostic logs through `ResponseSanitizer.Sanitize(...)`.
* **AES-256-GCM AAD Binding & Key Buffer Zeroing (`AesGcmEncryptedStore`)**
  * Bound each encrypted store blob to its logical storage key using AES-256-GCM associated data (AAD) with transparent one-time migration for legacy blobs, and zeroed symmetric key buffers in memory immediately after encryption/decryption.
* **Updater & Redirect Hardening (`UpdateChecker`, `WindowsUpdateInstaller`)**
  * Disabled automatic redirects in `UpdateChecker` and validated every redirect hop against `UpdatePolicy.IsTrustedReleaseDownloadUrl`.
  * Verified `Process.Start` succeeded in `WindowsUpdateInstaller` before shutting down the running instance.
* **Unit Tests**
  * Added tests for JSON string leaf redaction and `UpdateChecker` redirect host enforcement.

## [0.2.5] - 2026-12-26

### Fixed

* **Multi-Monitor & Mixed-DPI Window Positioning (`WindowBoundsPersistence`, `TrayTooltipWindow`)**
  * Added per-monitor effective DPI resolution (`MonitorFromPoint` + `GetDpiForMonitor`) and pure `ScreenPlacementMath` geometry helpers so saved bounds validation (`IsVisibleOnAnyScreen`) compares DIPs against per-monitor DIP work areas instead of raw physical pixels.
  * Updated `PositionNearTaskbar`, `PositionNearRect`, and `TrayTooltipWindow.PositionAtScreenPoint` to calculate clamped physical pixel coordinates on the target display and position via `SetWindowPos`, eliminating cross-DPI offset drift on mixed-DPI multi-monitor setups.
  * Ensured `DashboardWindow` persists final bounds on `Closing`.
* **Responsive Dashboard Model Share Bars**
  * Replaced the hardcoded `620 * fraction` bar width in `DashboardWindow` with a responsive star-width proportional `Grid` matching `PopoverWindow`, preventing overflow at minimum window width and properly filling wide/maximized windows.
* **Unit Tests**
  * Added `ScreenPlacementTests` covering high-DPI visibility validation, mixed-DPI multi-monitor clamping, and bottom/top taskbar tooltip placement.

## [0.2.4] - 2026-12-26

### Changed

* **Coalesced UI & System Tray Redraws**
  * Coalesced bursts of ViewModel `PropertyChanged` events in `TrayController`, `PopoverWindow`, and `FloatingWidgetWindow` into a single UI dispatch per update cycle, eliminating ~6–11× redundant SkiaSharp icon allocations and WPF visual tree rebuilds per refresh.
  * Skipped `PopoverWindow` redraws while hidden (`!IsVisible`) and filtered irrelevant non-visual property changes in `FloatingWidgetWindow`.
* **Off-Thread Taskbar UI Automation Probing**
  * Moved `TaskbarDockController` UI Automation (`AutomationElement.FindAll`) inspection off the WPF UI thread onto a single-flight background task with immediate Win32 child-window fallback, preventing UI thread stalls during Explorer transitions.
* **Debounced Settings Persistence & Cached Rendering Resources**
  * Added 250 ms debounced atomic disk writes and clean shutdown flushing (`Flush()` / `Dispose()`) to `JsonSettingsStore` so opacity slider drags and window resizes no longer write synchronously on every mouse event.
  * Cached static `SKTypeface` instances in `TrayIconRenderer` and `ActivityChartControl`, and froze dynamic WPF brushes/effects and cached font families in `WidgetMetricCardBuilder`.

## [0.2.3] - 2026-12-26

### Fixed

* **Thread-Safe Diagnostic Logging (`RequestLogger`)**
  * Synchronized `RequestLogger` collection access with a dedicated lock, added `GetSnapshot()` for lock-safe reads in `DevModeWindow`, and implemented `IDisposable` with race-free disposal of debounced save `CancellationTokenSource`s.
* **Atomic Single-Flight Refresh & Update Guards**
  * Replaced non-atomic `IsLoading` / `IsChecking` / `IsInstalling` boolean checks with `SemaphoreSlim` single-flight gates across `BudgetViewModel.RefreshAsync`, `AntigravityViewModel.RefreshAsync` / `LoadModelsAsync`, and `UpdateViewModel.PerformCheckAsync` / `InstallUpdateAsync`.
  * Made `BudgetViewModel` cached daily-spend projections thread-safe and ensured timer/scheduler `CancellationTokenSource`s are always cleanly disposed when restarted or torn down.
* **Unit Tests**
  * Added concurrency tests verifying multi-threaded `RequestLogger` safety and single-flight gating across all three ViewModels.

## [0.2.2] - 2026-12-25

### Added

* **One-Click In-App Self-Updater with SHA-256 Verification**
  * Added `WindowsUpdateInstaller` (`IUpdateInstaller`) so clicking **Install Update** downloads the official `LLMBudgetTracker-Setup-<version>.exe` and `SHA256SUMS.txt` from trusted GitHub HTTPS hosts (validating every redirect), verifies the SHA-256 checksum in constant time before execution, launches the per-user Inno Setup installer silently (`/SILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS`, no UAC required), and cleanly shuts down the running instance.
  * Added silent auto-relaunch (`--relaunch` with `Check: WizardSilent`) to `installer/LLMBudgetTracker.iss` so the updated app starts back up automatically once installation finishes.
  * Added automatic browser fallback to the GitHub Release page on non-x64 / portable builds where no matching Setup `.exe` exists.
* **Manual Update Check & Live Progress in Settings**
  * Added **Check Now**, live update status feedback, an inline **Install vX.Y.Z** action button, and a progress bar under **Settings → General**.
* **Unit Tests**
  * Added tests covering immediate release detection, trusted GitHub download host filtering, `SHA256SUMS.txt` parsing, `UpdateChecker.DecodeRelease` asset extraction, manual `CheckNowAsync`, and `InstallUpdateAsync` (111/111 unit tests passing).

### Changed

* **Faster, Immediate Update Detection**
  * Removed the 12-hour `MinimumReleaseAge` cooldown (`TimeSpan.Zero`), shortened automatic polling (`CheckInterval`) from 12 hours to **1 hour**, and triggered an immediate update check on app startup whenever automatic update checks are enabled.
* **Overview Popover Update Banner**
  * Replaced the broken `winget upgrade` instructions and **Copy Command** button in `PopoverWindow` with a direct **Install Update** button and live download/verification progress bar.

## [0.2.1] - 2026-12-25

### Added

* **Dedicated Always-On App Tray Icon**
  * Added a permanent **LLM Budget Tracker** system tray icon (`Assets\AppIcon.ico`) that always stays visible while the app is running, independent of whether provider metric tray icons or the progress bar widget are shown.
  * Left-clicking the App Tray Icon toggles the Overview popover (automatically selecting an active provider tab) or opens **Settings** directly if no provider is configured yet; hovering shows a combined summary of active providers; right-clicking opens the full app context menu (including a new **Show Provider Tray Icons** toggle).
  * Anchored Windows toast notifications permanently to the App Tray Icon.
* **Active-Provider Gating Across Settings, Tray & Widget**
  * Added `BudgetViewModel.IsLiteLLMConfigured` / `IsLiteLLMActive` and `AntigravityViewModel.IsConfigured` / `IsActive` (with live `DevMode` and credential/CLI change reactivity).
  * Provider-specific settings, provider metric tray icons, widget rows, combined tooltips, and the widget's right-click **Visible Metrics** menu now only appear for providers that are both **enabled and configured** (or simulated in Developer Mode).
* **Unit Tests**
  * Added active-provider gating tests for LiteLLM and Antigravity and updated tray/widget independence tests (110/110 unit tests passing).

### Changed

* **Redesigned Settings Window (Windows 11 Fluent Sidebar Navigation)**
  * Rebuilt `SettingsWindow` (`720×620`) with a left navigation sidebar splitting settings into four focused pages: **Providers**, **Appearance & Tray**, **Taskbar & Widget**, and **General**.
  * Unified the **LiteLLM Proxy** and **Antigravity / Gemini** provider cards with live status pills, collapsible bodies when disabled, collapsible credentials/CLI sections once configured, and provider-scoped features (**Daily Activity charts** under LiteLLM; **Windows Toast alerts** under Antigravity).
  * Consolidated shared visual formatting (**Indicator Style**, **Line Position**, **Show remaining instead of used**, and LiteLLM-only **Value Format**) plus **System Tray Icons** (including Antigravity tray mode/icons when active) under **Appearance & Tray**.
  * Replaced the nested **Dock to Taskbar** checkbox with a **Floating Window** / **Docked on Taskbar** segmented selector under **Taskbar & Widget**, and hid the **Visible Metrics** card/submenu whenever fewer than two active metrics exist.
  * Replaced the negative **Hide System Tray Icons** toggle with a positive **Show provider metric icons in system tray** toggle (`BudgetViewModel.ShowProviderTrayIcons`, preserving existing `ui.hideSystemTrayIcons` persistence), and removed the forced coupling between provider tray icons and the progress bar widget.
  * Added a smart default landing tab (opens **Providers** when no provider is configured; otherwise remembers the last selected tab in the session) and inline **Configure Providers →** banners on display pages when no provider is active.
* **Upgraded to .NET 11**
  * Upgraded all projects (`LLMBudgetTracker.Core`, `LLMBudgetTracker.App`, `LLMBudgetTracker.Tests`) from `net9.0` / `net9.0-windows` to `net11.0` / `net11.0-windows`, updated GitHub Actions CI & Release workflows to `dotnet-version: "11.0.x"`, and resolved `.NET 11` WPF/WinForms compatibility (`CS0104` / `WFO2000`).

## [0.2.0] - 2026-12-21

### Added

* **Native Windows Taskbar Docking for Progress Bar Widget**
  * Added a **Dock to Taskbar** mode alongside the existing Floating mode, toggleable from **Settings → Display & Taskbar**, the system tray context menu, or the widget's right-click menu.
  * Added **seamless drag-to-dock & drag-to-undock**: dragging the floating widget onto any monitor's taskbar docks it at the drop position; dragging a docked widget vertically off the taskbar undocks it back to Floating mode.
  * Added **auto empty-space placement** (`TaskbarPlacementPolicy` + Win32/UI Automation inspection) defaulting just to the left of the system tray, with manual horizontal drag repositioning, **Lock Taskbar Position**, and **Auto-Position on Taskbar** reset.
  * Added **multi-monitor & mixed-DPI taskbar support** (`Shell_TrayWnd` on primary and `Shell_SecondaryTrayWnd` on secondary displays) with automatic recovery across `explorer.exe` restarts (`TaskbarCreated`).
  * Added **fullscreen & auto-hide awareness**: the docked widget automatically hides when a fullscreen application covers its monitor or when a Windows auto-hide taskbar collapses, and reappears smoothly without stealing focus (`WS_EX_NOACTIVATE`).
* **Selectable Docked Multi-Metric Layouts**
  * Added a lightweight `IWidgetLayoutRenderer` abstraction (`WidgetLayoutFactory`) with two selectable taskbar layouts:
    * **Horizontal strip** (`HorizontalStripWidgetLayout`) — side-by-side compact pills along the taskbar.
    * **Compact 2-row stack** (`CompactStackWidgetLayout`) — slim 2-row stack / grid inside the taskbar height.
* **Docked Visual Styles & Taskbar Theme Awareness**
  * Added **Native Taskbar Blend** (default when docked): transparent outer shell synced to Windows' taskbar Light/Dark theme (`SystemUsesLightTheme` via `ThemeHelper.IsDarkTaskbarTheme()`) with a subtle Windows 11-style rounded hover highlight.
  * Added a toggle to switch to **Smoked Glass Pill** while docked (retaining the frosted capsule, specular rim, and opacity slider).
* **Optional Hidden System Tray Icons**
  * Added **Hide System Tray Icons** toggle in Settings and the widget context menu so the app can run solely from the progress bar widget.
  * Added safety invariants in `BudgetViewModel`: enabling tray hiding automatically enables the widget, and hiding/closing the widget automatically restores system tray icons so the app can never become unreachable.
  * Added full app controls directly to the widget right-click menu (**Open Overview**, **Open Dashboard**, **Refresh Now**, docking/layout/style controls, **Hide System Tray Icons**, **Settings…**, **Quit App**).
* **Unit Tests**
  * Added `tests/LLMBudgetTracker.Tests/TaskbarDockingTests.cs` (7 new test cases; 108/108 passing) covering storage round-trips, vertical fit across Windows 10/11 taskbars, empty-gap auto-placement, clamping, drag dock/undock transitions, and `HideSystemTrayIcons` safety invariants.

### Changed

* **Docked Click & Popover Anchoring**
  * Single-clicking the docked widget now toggles `PopoverWindow` anchored directly above (or below, for a top taskbar) the widget via `WindowBoundsPersistence.PositionNearRect(...)`; dragging past a 6 px threshold repositions or undocks it.
  * Docked width, custom horizontal taskbar offset, and target monitor are persisted independently from floating window bounds so switching modes preserves both layouts.
* **Notifications Without Tray Icons**
  * Updated `WindowsNotificationService` to dispatch Windows toast/balloon notifications using a short-lived transient `NotifyIcon` whenever system tray icons are hidden.
* **Settings UI**
  * Updated **Settings → Display & Taskbar** (`SettingsWindow.xaml` / `SettingsWindow.xaml.cs`) with controls for taskbar docking, multi-metric layout, docked visual style, taskbar position lock, auto-position reset, and hiding system tray icons.
