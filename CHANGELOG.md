# Changelog

All notable changes to **LLM Budget Tracker (Windows)** are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/).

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
