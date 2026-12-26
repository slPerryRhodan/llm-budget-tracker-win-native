# Instructions

## Project Overview

This repository is the native **Windows (C# / .NET 11 + WPF)** port of the macOS Swift app **LLM Budget Tracker**.

- **Target stack:** `.NET 11`, `WPF` (`ThemeMode="System"` Fluent theme), `System.Windows.Forms.NotifyIcon` (system tray), `SkiaSharp` (`SkiaSharp.Views.WPF`), `CommunityToolkit.Mvvm`, `xUnit`.
- **Solution layout:**
  - `src\LLMBudgetTracker.Core\` — OS-agnostic domain models, LiteLLM API client, caching, ViewModels, and platform interfaces (`net11.0`).
  - `src\LLMBudgetTracker.App\` — Windows WPF UI, system tray & taskbar-docked widget, Windows Credential Manager + AES-256-GCM store, Registry autostart, network monitor (`net11.0-windows`).
  - `tests\LLMBudgetTracker.Tests\` — OS-agnostic Core xUnit unit tests (`net11.0`).
  - `tests\LLMBudgetTracker.App.Tests\` — Windows platform integration tests (`net11.0-windows`).
  - `installer\LLMBudgetTracker.iss` — per-user Inno Setup 6 installer (no admin UAC required).
  - `.github\workflows\` — `ci.yml` and `release.yml`.

## Locked-In Design & Security Rules

- **Culture-invariant formatting:** Always use `CultureInfo.InvariantCulture` for currency (`$%.2f`), percentages, CSV numbers, and `yyyy-MM-dd` UTC day keys (do not let Windows locale decimal commas leak into formatted outputs).
- **Secure storage:**
  - API key (`LLMBudgetTracker/litellm-api-key`) and 256-bit AES-GCM cache key (`LLMBudgetTracker/encrypted-store-key`) are stored in **Windows Credential Manager** (`CRED_PERSIST_LOCAL_MACHINE`, current user / this device only).
  - Local cache & diagnostic logs are encrypted with **AES-256-GCM** in `%LOCALAPPDATA%\LLMBudgetTracker\store\`.
  - Preferences live in `%LOCALAPPDATA%\LLMBudgetTracker\settings.json`.
  - Never write API keys or secrets in plaintext to disk or logs.
- **Endpoint security:** Enforce `HTTPS` for remote proxies; allow `HTTP` strictly for loopback (`localhost`, `127.0.0.1`, `[::1]`).
- **Taskbar UX:** Single permanent system tray icon with live Fluent hover tooltip + optional toggleable `FloatingWidgetWindow` (floating always-on-top or docked on the Windows taskbar) supporting all 6 indicator styles (`Bar`, `Ring`, `Dot`, `Line`, `ColoredText`, `TextOnly`).
- **Packaging & updates:** Unpackaged self-contained build (`PublishSingleFile=false`) + per-user Inno Setup installer; Launch at Login via `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`; hourly GitHub Releases update check with user-initiated SHA-256 verified silent auto-installer.

## Build, Test & Run

After making code changes, verify build and tests pass with 0 warnings and 0 errors:

```powershell
dotnet build LLMBudgetTracker.sln --configuration Release
dotnet test tests\LLMBudgetTracker.Tests\LLMBudgetTracker.Tests.csproj --configuration Release --no-build
dotnet test tests\LLMBudgetTracker.App.Tests\LLMBudgetTracker.App.Tests.csproj --configuration Release --no-build
```

Run the app locally:

```powershell
dotnet run --project src\LLMBudgetTracker.App\LLMBudgetTracker.App.csproj
```

## Current Status & Remaining Follow-Up Items

1. **Interactive UI & Visual Polish:**
   - Test live against a real LiteLLM proxy and Antigravity CLI across multi-monitor setups and DPI scales (100%–200%), verifying Light/Dark Windows 10 & 11 contrast across `TrayTooltipWindow`, `PopoverWindow`, `DashboardWindow`, `SettingsWindow`, and `FloatingWidgetWindow`.
2. **Code Review Remediation Roadmap (Patch Releases `v0.2.3`–`v0.2.8`):**
   - [x] **Point 1 (`v0.2.3`) — Concurrency & Thread-Safety:** Synchronize `RequestLogger` access and snapshot reads, dispose replaced `CancellationTokenSource`s (`RequestLogger`, `BudgetViewModel`, `UpdateViewModel`), and guard refreshes/checks with `SemaphoreSlim` single-flight locks.
   - [x] **Point 2 (`v0.2.4`) — Performance, UI Jank & Redundant Rendering:** Coalesce `PropertyChanged`-driven UI/tray rebuilds (skip hidden `PopoverWindow` redraws), move `TaskbarDockController` UI Automation probing off the UI thread, debounce `JsonSettingsStore` disk writes with clean shutdown flush, cache `SKTypeface`s, and freeze dynamic WPF brushes.
   - [x] **Point 3 (`v0.2.5`) — Windows DPI & UI Layout Fixes:** Fix DIP vs. physical-pixel coordinate mismatches in `WindowBoundsPersistence` and `TrayTooltipWindow` across multi-monitor/mixed-DPI setups, and replace hardcoded `620 * fraction` Model Share bar widths in `DashboardWindow` with responsive star-width grids.
   - [x] **Point 4 (`v0.2.6`) — Security & Privacy Hardening:** Sanitize Antigravity CLI diagnostic logs and JSON string leaf values in `ResponseSanitizer`, bind `AesGcmEncryptedStore` ciphertext with key-name AAD and zero key buffers, check `Process.Start` before shutdown in `WindowsUpdateInstaller`, and validate redirect hosts in `UpdateChecker`.
   - [x] **Point 5 (`v0.2.7`) — Architecture, Maintainability & Cleanup:** Extract shared shell/widget preferences from `BudgetViewModel`, replace `LiveChartsCore` pre-release RC dependency with custom SkiaSharp controls, add global unhandled exception crash logging in `App.xaml.cs`, remove dead code/unused params, make `AntigravityViewModel` disposable, and sync stale `AGENTS.md` / `README.md` docs.
   - [x] **Point 6 (`v0.2.8`) — Testing & CI/Release Improvements:** Add a `net11.0-windows` integration test project (`LLMBudgetTracker.App.Tests`) covering Windows services, enable `TreatWarningsAsErrors` and clean `NoWarn`, and add `win-arm64` Inno Setup installer support in `release.yml` and `WindowsUpdateInstaller`.
