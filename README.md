# LLM Budget Tracker for Windows

A native Windows (.NET 9 / WPF) port of [LLM Budget Tracker](https://github.com/ilja82/llm-budget-tracker) that sits in your Windows system tray and monitors your LiteLLM proxy budget usage, pacing, and daily activity charts.

## Features

- **Dynamic Windows System Tray Icon**: Renders a crisp DPI-aware progress ring, percent badge, or status dot with automatic Windows Light/Dark taskbar awareness and hover tooltips.
- **Optional Floating Mini Widget**: Toggleable always-on-top draggable pill widget mirroring the macOS menu bar's wide progress bar / line / text styles.
- **Transient Tray Popover**: Shows remaining/used budget, pacing badge (`On track`, `Watch usage`, `Near limit`, `Likely to exceed`), reset timing, projected spend, daily activity chart (Spend / Tokens / Requests, filterable by model), and model spend breakdown (`This month`, `Last 28 days`, `This week`, `Last week`).
- **Dashboard Window**: Resizable analytics window with 8 KPI tiles, daily tokens/requests/weekday/model-share charts, per-day model cost breakdowns, persisted window bounds, and CSV export (with spreadsheet formula-injection protection).
- **Multi-Level LiteLLM Budget Resolution**: Resolves the strictest limit across key (`/key/info` + `budget_limits`), team member (`/team/{id}/members/me` or team default member budget), team (`/team/info`), and user (`/v2/user/info`), including active temporary budget increases (`temp_budget_increase` / `temp_budget_expiry`).
- **Windows-Native Security**:
  - API key and AES-256-GCM cache key stored in **Windows Credential Manager** (`CRED_PERSIST_LOCAL_MACHINE`, current user / this device only).
  - Daily activity cache and diagnostic request logs encrypted locally with **AES-256-GCM** in `%LOCALAPPDATA%\LLMBudgetTracker\`.
  - Strict HTTPS enforcement for remote proxies (HTTP permitted only for `localhost`, `127.0.0.1`, `[::1]`).
- **Launch at Login & Network Recovery**: Per-user startup entry via `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` (no admin required) and automatic refresh when network connectivity returns.
- **Developer Mode (DEBUG builds)**: Click the version number in Settings 7 times to unlock the synthetic test data simulator and sanitized API request log inspector.

## Build & Run

Requires the **.NET 9 SDK**.

```powershell
# Run all unit tests
dotnet test tests\LLMBudgetTracker.Tests\LLMBudgetTracker.Tests.csproj --configuration Release

# Build the Windows WPF app
dotnet build src\LLMBudgetTracker.App\LLMBudgetTracker.App.csproj --configuration Release

# Run the app
dotnet run --project src\LLMBudgetTracker.App\LLMBudgetTracker.App.csproj
```

## Installer

Build a self-contained single-file publish and compile the per-user Inno Setup 6 installer (`installer\LLMBudgetTracker.iss`), or tag a release (`v*`) to let GitHub Actions build and attach the installer and portable zips automatically.

## License

MIT License — see [LICENSE](LICENSE). Based on the original macOS [LLM Budget Tracker](https://github.com/ilja82/llm-budget-tracker) by `ilja82`.
