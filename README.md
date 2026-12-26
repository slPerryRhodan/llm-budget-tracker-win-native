# LLM Budget Tracker for Windows

A native Windows (.NET 11 / WPF) port of [LLM Budget Tracker](https://github.com/ilja82/llm-budget-tracker) that sits in your Windows system tray and monitors both **LiteLLM proxy budgets** and **Google Antigravity / Gemini quota limits** (5-hour & weekly windows, model groups, and pacing).

## Features

- **Side-by-Side Providers (LiteLLM + Antigravity / Gemini)**: Enable LiteLLM, Antigravity/Gemini, or both simultaneously with automatic provider switching in the Popover and Dashboard.
- **Antigravity / Gemini Quota Tracking (`agy` CLI)**: Polls `agy usage --json` (reusing your existing `agy` login) for 5-hour and weekly Gemini & third-party model quota buckets, displays active CLI model settings, loads full thinking-level model variants on demand via `agy models`, computes window pacing, stores encrypted local quota snapshots for trend charts and CSV export, and supports opt-in Windows toast notifications at 20% / 5% remaining and on quota resets.
- **Dynamic Multi-Slot System Tray Icons**: Renders crisp DPI-aware progress rings, bars, lines, or dots with automatic Windows Light/Dark taskbar awareness, subtle corner glyphs (`$`, `G`, `5h`, `W`, `3P`), per-provider icons, and optional separate tray icons per Antigravity metric.
- **Unified Multi-Row Floating Mini Widget**: Toggleable always-on-top draggable frosted pill that stacks slim progress bars for any combination of enabled metrics (`5h`, `Wk`, `3P`, `LLM`) and collapses to a single-row pill when only one metric is active.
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

Requires the **.NET 11 SDK**.

```powershell
# Run all unit tests
dotnet test tests\LLMBudgetTracker.Tests\LLMBudgetTracker.Tests.csproj --configuration Release

# Build the Windows WPF app
dotnet build src\LLMBudgetTracker.App\LLMBudgetTracker.App.csproj --configuration Release

# Run the app
dotnet run --project src\LLMBudgetTracker.App\LLMBudgetTracker.App.csproj
```

## Installer

Build a self-contained publish (`PublishSingleFile=false`) and compile the per-user Inno Setup 6 installer (`installer\LLMBudgetTracker.iss`), or tag a release (`v*`) to let GitHub Actions build and attach the installer and portable zips automatically.

## License

MIT License — see [LICENSE](LICENSE). Based on the original macOS [LLM Budget Tracker](https://github.com/ilja82/llm-budget-tracker) by `ilja82`.
